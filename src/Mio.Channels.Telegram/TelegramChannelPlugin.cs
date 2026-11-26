using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Plugins;
using Mio.Core.Storage;

namespace Mio.Channels.Telegram;

/// <summary>Telegram Bot 通道插件，基于长轮询收信并支持文本分段发送与文件/图片投递。</summary>
public sealed class TelegramChannelPlugin : IChannelPlugin, IToolProvider {
	public string ChannelId => "tg-main";
	public string ChannelType => "telegram";
	public string DisplayName => "Telegram Bot";
	public string Name => "telegram";

	private static readonly HashSet<string> DefaultAllowedMethods = new([
		"getMe", "getChat", "getChatMember", "getChatMemberCount", "getChatAdministrators",
		"sendMessage", "sendPhoto", "sendDocument", "sendChatAction", "setMessageReaction",
		"sendPoll", "editMessageText", "deleteMessage"
	], StringComparer.Ordinal);
	private readonly Lock Sync = new();
	private CancellationTokenSource? Lifetime;
	private CancellationTokenSource? SessionCancel;
	private Task Worker = Task.CompletedTask;
	private volatile ChannelStatus Status = new("offline", "");
	private volatile BotSession? ActiveSession;
	private volatile IBlobStore? Blobs;
	private volatile HashSet<string> AllowedMethods = DefaultAllowedMethods;

	/// <summary>Telegram Bot HTTP API 会话封装，统一处理 JSON 与表单上传请求。</summary>
	private sealed class BotSession(HttpClient http, string api_base, string token) : IDisposable {
		private readonly HttpClient Http = http;
		private readonly string ApiBase = api_base.TrimEnd('/');
		private readonly string Token = token;

		internal async Task<JsonObject> CallJsonAsync(string method, JsonObject parameters, CancellationToken ct) {
			using var content = new StringContent(parameters.ToJsonString(), Encoding.UTF8, "application/json");
			return await PostAsync(method, content, ct);
		}

		internal Task<JsonObject> CallMultipartAsync(string method, MultipartFormDataContent form, CancellationToken ct) {
			return PostAsync(method, form, ct);
		}

		internal async Task<(byte[] Data, string? ContentType)?> DownloadFileAsync(string file_id, int max_bytes, CancellationToken ct) {
			JsonObject info = await CallJsonAsync("getFile", new JsonObject { ["file_id"] = file_id }, ct);
			string? file_path = info["result"]?["file_path"]?.ToString();
			if (string.IsNullOrWhiteSpace(file_path)) {
				return null;
			}
			string url = $"{ApiBase}/file/bot{Token}/{file_path.TrimStart('/')}";
			using HttpResponseMessage response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
			if (!response.IsSuccessStatusCode) {
				return null;
			}
			if (response.Content.Headers.ContentLength is long len && len > max_bytes) {
				return null;
			}
			await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
			using var buffer = new MemoryStream();
			byte[] chunk = new byte[16 * 1024];
			int read;
			while ((read = await stream.ReadAsync(chunk, ct)) > 0) {
				if (buffer.Length + read > max_bytes) {
					return null;
				}
				buffer.Write(chunk, 0, read);
			}
			return buffer.Length == 0 ? null : (buffer.ToArray(), response.Content.Headers.ContentType?.MediaType);
		}

		private async Task<JsonObject> PostAsync(string method, HttpContent content, CancellationToken ct) {
			string url = $"{ApiBase}/bot{Token}/{method}";
			using HttpResponseMessage response = await Http.PostAsync(url, content, ct);
			string text = await response.Content.ReadAsStringAsync(ct);
			JsonObject parsed = JsonNode.Parse(text)?.AsObject() ?? throw new InvalidDataException("Telegram 响应格式无效");
			if (parsed["ok"]?.GetValue<bool>() != true) {
				string description = parsed["description"]?.ToString() ?? $"HTTP {(int)response.StatusCode}";
				throw new IOException("Telegram API 错误：" + description);
			}
			return parsed;
		}

		public void Dispose() {
			Http.Dispose();
		}
	}

	private static string? Field(JsonObject? node, string key) {
		return node?[key]?.ToString();
	}

	private static string SanitizeError(string message, string? bot_token) {
		return string.IsNullOrEmpty(bot_token) ? message : message.Replace(bot_token, "***", StringComparison.Ordinal);
	}

	private static string? ResolveToken(JsonObject settings) {
		string? env = Field(settings, "TokenEnv");
		if (!string.IsNullOrWhiteSpace(env)) {
			string? from_env = Environment.GetEnvironmentVariable(env);
			if (!string.IsNullOrWhiteSpace(from_env)) {
				return from_env.Trim();
			}
		}
		string? file = Field(settings, "TokenFile");
		if (!string.IsNullOrWhiteSpace(file)) {
			string path = Path.GetFullPath(file);
			if (File.Exists(path)) {
				string text = File.ReadAllText(path).Trim();
				if (!string.IsNullOrWhiteSpace(text)) {
					return text;
				}
			}
		}
		return null;
	}

	private static HttpClient BuildClient(string? proxy_url) {
		var handler = new SocketsHttpHandler {
			PooledConnectionLifetime = TimeSpan.FromMinutes(5),
			ConnectTimeout = TimeSpan.FromSeconds(15)
		};
		if (!string.IsNullOrWhiteSpace(proxy_url)) {
			handler.Proxy = new WebProxy(proxy_url.Trim());
			handler.UseProxy = true;
		}
		return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
	}

	public Task StartAsync(ChannelContext context, CancellationToken cancellation_token) {
		cancellation_token.ThrowIfCancellationRequested();
		Blobs = context.Blobs;
		if (context.Settings["Telegram"]?["AllowedMethods"] is JsonArray custom_methods) {
			var set = new HashSet<string>(DefaultAllowedMethods, StringComparer.Ordinal);
			foreach (JsonNode? item in custom_methods) {
				if (item?.ToString() is { Length: > 0 } method_name) {
					set.Add(method_name);
				}
			}
			AllowedMethods = set;
		}
		lock (Sync) {
			if (Lifetime is null) {
				Lifetime = new();
				Status = new("reconnecting", "正在连接 Telegram Bot");
				Worker = RunAsync(context, Lifetime.Token);
			}
		}
		return Task.CompletedTask;
	}

	/// <summary>验证 Bot Token 并持续调用 getUpdates 拉取新消息，异常时指数退避重连。</summary>
	private async Task RunAsync(ChannelContext context, CancellationToken token) {
		long offset = 0;
		int backoff = 2;
		while (!token.IsCancellationRequested) {
			using var loop_cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
			lock (Sync) {
				SessionCancel = loop_cancel;
			}
			BotSession? session = null;
			string? active_token = null;
			try {
				JsonObject settings = context.Settings["Telegram"]?.AsObject()
					?? throw new InvalidDataException("缺少 Channels.Telegram 配置节");
				string bot_token = ResolveToken(settings)
					?? throw new InvalidDataException("未找到 Telegram Bot Token（请配置环境变量或 TokenFile）");
				active_token = bot_token;
				string api_base = Field(settings, "ApiBaseUrl") is { Length: > 0 } custom ? custom : "https://api.telegram.org";
				string? proxy_url = Field(settings, "ProxyUrl");
				int poll_timeout = int.TryParse(Field(settings, "PollTimeoutSeconds"), out int pt) ? Math.Clamp(pt, 5, 50) : 25;

				HttpClient http = BuildClient(proxy_url);
				session = new BotSession(http, api_base, bot_token);
				JsonObject me = await session.CallJsonAsync("getMe", new JsonObject(), loop_cancel.Token);
				string username = me["result"]?["username"]?.ToString() ?? me["result"]?["id"]?.ToString() ?? "bot";
				ActiveSession = session;
				Status = new("connected", $"Telegram @{username} 已连接", DateTimeOffset.UtcNow);
				backoff = 2;

				while (!loop_cancel.Token.IsCancellationRequested) {
					var req = new JsonObject {
						["timeout"] = poll_timeout,
						["allowed_updates"] = new JsonArray("message")
					};
					if (offset > 0) {
						req["offset"] = offset;
					}
					JsonObject updates = await session.CallJsonAsync("getUpdates", req, loop_cancel.Token);
					if (updates["result"] is JsonArray list) {
						foreach (JsonNode? item in list) {
							if (item is not JsonObject update) {
								continue;
							}
							if (update["message"] is JsonObject message) {
								try {
									await HandleInboundAsync(context, session, message, loop_cancel.Token);
								}
								catch (OperationCanceledException) when (loop_cancel.IsCancellationRequested) {
									throw;
								}
								catch {
									// Isolate per-message inbound failure so subsequent updates and polling continue.
								}
							}
							if (update["update_id"]?.GetValue<long>() is long uid && uid >= offset) {
								offset = uid + 1;
							}
						}
					}
				}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested) {
				break;
			}
			catch (OperationCanceledException) when (loop_cancel.IsCancellationRequested) {
				backoff = 2;
				continue;
			}
			catch (Exception error) {
				Status = new("reconnecting", $"等待重连（{backoff}s 后）", last_error: SanitizeError(error.Message, active_token));
			}
			finally {
				ActiveSession = null;
				session?.Dispose();
				lock (Sync) {
					if (ReferenceEquals(SessionCancel, loop_cancel)) {
						SessionCancel = null;
					}
				}
			}
			if (!token.IsCancellationRequested) {
				try {
					await Task.Delay(TimeSpan.FromSeconds(backoff), token);
				}
				catch (OperationCanceledException) {
					break;
				}
				backoff = Math.Min(30, backoff * 2);
			}
		}
	}

	/// <summary>过滤机器人自身消息后，将 Telegram 私聊或群聊消息及下载的入站媒体写入对应本地会话。</summary>
	private async Task HandleInboundAsync(ChannelContext context, BotSession session, JsonObject message, CancellationToken token) {
		JsonObject? chat = message["chat"] as JsonObject;
		JsonObject? from = message["from"] as JsonObject;
		if (chat is null || from is null || from["is_bot"]?.GetValue<bool>() == true) {
			return;
		}
		string? chat_type = chat["type"]?.ToString();
		string? chat_id = chat["id"]?.ToString();
		string? user_id = from["id"]?.ToString();
		string? message_id = message["message_id"]?.ToString();
		if (string.IsNullOrEmpty(chat_id) || string.IsNullOrEmpty(user_id)) {
			return;
		}
		string? conversation_id = chat_type switch {
			"private" => context.Router.ResolvePrivate(ChannelType, ChannelId, user_id),
			"group" or "supergroup" => context.Router.ResolveGroup(ChannelType, chat_id),
			_ => null
		};
		if (conversation_id is null) {
			return;
		}
		string text = ExtractText(message);
		List<Upload> uploads = await DownloadInboundMediaAsync(session, message, token);
		if (string.IsNullOrWhiteSpace(text) && uploads.Count == 0) {
			return;
		}
		string display = BuildDisplayName(from, user_id);
		context.Inbound.AppendInbound(
			conversation_id,
			ChannelType,
			ChannelId,
			user_id,
			display,
			text,
			string.IsNullOrEmpty(message_id) ? null : $"{chat_id}:{message_id}",
			uploads);
	}

	private static async Task<List<Upload>> DownloadInboundMediaAsync(BotSession session, JsonObject message, CancellationToken token) {
		const int MAX_MEDIA_BYTES = 15 * 1024 * 1024;
		var uploads = new List<Upload>();
		try {
			if (message["photo"] is JsonArray { Count: > 0 } photos) {
				JsonObject? largest = photos.OfType<JsonObject>().LastOrDefault();
				string? file_id = largest?["file_id"]?.ToString();
				if (!string.IsNullOrWhiteSpace(file_id)) {
					(byte[] Data, string? ContentType)? downloaded = await session.DownloadFileAsync(file_id, MAX_MEDIA_BYTES, token);
					if (downloaded is not null) {
						uploads.Add(new Upload("telegram-photo.jpg", downloaded.Value.ContentType ?? "image/jpeg", downloaded.Value.Data));
					}
				}
			}
			if (message["document"] is JsonObject doc && doc["file_id"]?.ToString() is { Length: > 0 } doc_id) {
				(byte[] Data, string? ContentType)? downloaded = await session.DownloadFileAsync(doc_id, MAX_MEDIA_BYTES, token);
				if (downloaded is not null) {
					string name = doc["file_name"]?.ToString() is { Length: > 0 } file_name ? file_name : "telegram-file.bin";
					string mime = doc["mime_type"]?.ToString() ?? downloaded.Value.ContentType ?? "application/octet-stream";
					uploads.Add(new Upload(name, mime, downloaded.Value.Data));
				}
			}
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested) {
			throw;
		}
		catch {
			// Fallback gracefully to text placeholder when Telegram file download fails.
		}
		return uploads;
	}

	private static string BuildDisplayName(JsonObject from, string fallback) {
		string first = from["first_name"]?.ToString() ?? "";
		string last = from["last_name"]?.ToString() ?? "";
		string combined = (first + " " + last).Trim();
		if (!string.IsNullOrEmpty(combined)) {
			return combined;
		}
		string? username = from["username"]?.ToString();
		return string.IsNullOrWhiteSpace(username) ? fallback : "@" + username;
	}

	private static string ExtractText(JsonObject message) {
		var parts = new List<string>();
		string? text = message["text"]?.ToString() ?? message["caption"]?.ToString();
		if (!string.IsNullOrWhiteSpace(text)) {
			parts.Add(text);
		}
		if (message["photo"] is JsonArray { Count: > 0 }) {
			parts.Add("[图片]");
		}
		if (message["document"] is JsonObject doc) {
			string? name = doc["file_name"]?.ToString();
			parts.Add(string.IsNullOrWhiteSpace(name) ? "[文件]" : $"[文件: {name}]");
		}
		if (message["sticker"] is JsonObject sticker) {
			string? emoji = sticker["emoji"]?.ToString();
			parts.Add(string.IsNullOrWhiteSpace(emoji) ? "[贴纸]" : $"[贴纸 {emoji}]");
		}
		if (message["voice"] is not null || message["audio"] is not null) {
			parts.Add("[语音]");
		}
		return string.Join(' ', parts).Trim();
	}

	public async Task StopAsync() {
		Task worker;
		lock (Sync) {
			Lifetime?.Cancel();
			worker = Worker;
		}
		try {
			await worker;
		}
		catch (OperationCanceledException) { }
		lock (Sync) {
			Lifetime?.Dispose();
			Lifetime = null;
			Status = new("offline", "");
		}
	}

	public Task ReconnectAsync() {
		lock (Sync) {
			if (SessionCancel is not null) {
				Status = new("reconnecting", "正在重连 Telegram");
				SessionCancel.Cancel();
			}
		}
		return Task.CompletedTask;
	}

	public ChannelStatus GetStatus() {
		return Status;
	}

	/// <summary>发送消息到 Telegram（超 4000 字自动分段，并逐个上传附件图片或文档）。</summary>
	public async Task<DeliveryReceipt> SendAsync(OutboundMessage message, CancellationToken cancellation_token) {
		BotSession? session = ActiveSession;
		if (session is null || Status.State != "connected") {
			return new("failed", null, "Telegram 通道离线", "offline");
		}
		string target = message.TargetAddress;
		string raw = target.StartsWith("group:", StringComparison.Ordinal) ? target[6..] : target.StartsWith("private:", StringComparison.Ordinal) ? target[8..] : target;
		if (!long.TryParse(raw, out long chat_id)) {
			return new("failed", null, "Telegram 会话地址无效", target);
		}
		try {
			string? last_id = null;
			if (!string.IsNullOrWhiteSpace(message.Text)) {
				foreach (string chunk in ChunkText(message.Text, 4000)) {
					JsonObject sent = await session.CallJsonAsync("sendMessage", new JsonObject { ["chat_id"] = chat_id, ["text"] = chunk }, cancellation_token);
					last_id = sent["result"]?["message_id"]?.ToString() ?? last_id;
				}
			}
			IBlobStore? blobs = Blobs;
			if (blobs is not null) {
				foreach (Attachment att in message.Attachments) {
					if (att.StoragePath is null) {
						continue;
					}
					string path = blobs.ResolvePath(att.StoragePath);
					if (!File.Exists(path)) {
						continue;
					}
					bool is_image = att.Kind == "image";
					using var form = new MultipartFormDataContent();
					form.Add(new StringContent(chat_id.ToString()), "chat_id");
					byte[] bytes = await File.ReadAllBytesAsync(path, cancellation_token);
					var file_content = new ByteArrayContent(bytes);
					file_content.Headers.ContentType = MediaTypeHeaderValue.Parse(string.IsNullOrWhiteSpace(att.MimeType) ? "application/octet-stream" : att.MimeType);
					form.Add(file_content, is_image ? "photo" : "document", string.IsNullOrWhiteSpace(att.OriginalName) ? "file" : att.OriginalName);
					JsonObject sent = await session.CallMultipartAsync(is_image ? "sendPhoto" : "sendDocument", form, cancellation_token);
					last_id = sent["result"]?["message_id"]?.ToString() ?? last_id;
				}
			}
			return last_id is null ? new("uncertain", null, "Telegram 未返回消息编号", null) : new("accepted", last_id, "Telegram 已接收", null);
		}
		catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException or ObjectDisposedException) {
			return new("uncertain", null, "未收到 Telegram 确认", error.Message);
		}
		catch (Exception error) {
			return new("failed", null, "Telegram 投递失败", error.Message);
		}
	}

	private static IEnumerable<string> ChunkText(string text, int max_len) {
		for (int i = 0; i < text.Length; i += max_len) {
			yield return text.Substring(i, Math.Min(max_len, text.Length - i));
		}
	}

	public IReadOnlyList<ToolDefinition> GetTools() {
		return [
			new() {
				Name = "telegram_call",
				Provider = Name,
				Category = "channel",
				Description = "调用白名单内的 Telegram Bot API 安全方法（仅在 Telegram 插件启用时可用）",
				InputSchema = JsonNode.Parse("""{"type":"object","properties":{"method":{"type":"string"},"parameters":{"type":"object"}},"required":["method","parameters"]}""")!.AsObject(),
				DeniedRoles = ["guest"]
			}
		];
	}

	public async Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		string method = arguments.Required("method");
		if (!AllowedMethods.Contains(method)) {
			throw new DomainError(403, "FORBIDDEN", $"Telegram API 方法 {method} 不在安全白名单内");
		}
		BotSession session = ActiveSession ?? throw new InvalidOperationException("Telegram 通道离线");
		return await session.CallJsonAsync(method, arguments["parameters"]?.AsObject() ?? new JsonObject(), cancellation_token);
	}
}
