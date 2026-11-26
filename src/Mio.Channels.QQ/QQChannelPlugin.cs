using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Plugins;
using Mio.Core.Storage;

namespace Mio.Channels.QQ;

/// <summary>QQ（NapCat OneBot11 正向 WebSocket）通道插件，负责保活收发消息并暴露 qq_call 工具。</summary>
public sealed class QQChannelPlugin : IChannelPlugin, IToolProvider {
	public string ChannelId => "qq-main";
	public string ChannelType => "qq";
	public string ConfigSection => "QQ";
	public string DisplayName => "QQ (NapCat)";
	public string Name => "qq";

	private const int MAX_INBOUND_MEDIA_BYTES = 15 * 1024 * 1024;
	private static readonly HttpClient MediaHttp = new() { Timeout = TimeSpan.FromSeconds(15) };
	private static readonly HashSet<string> DefaultAllowedActions = new([
		"get_status", "get_login_info", "get_group_info", "get_group_list",
		"get_group_member_info", "get_group_member_list", "get_friend_list", "get_stranger_info",
		"get_msg", "send_like", "set_msg_emoji_like", "send_poke", "group_poke", "friend_poke"
	], StringComparer.Ordinal);
	private readonly Lock Sync = new();
	private CancellationTokenSource? Lifetime;
	private Task Worker = Task.CompletedTask;
	private Connection? Current;
	private volatile ChannelStatus Status = new("offline", "");
	private volatile IBlobStore? Blobs;
	private volatile HashSet<string> AllowedActions = DefaultAllowedActions;

	/// <summary>单次 WebSocket 连接封装，通过 echo 字段匹配 OneBot11 请求与异步响应。</summary>
	private sealed class Connection : IDisposable {
		internal string LoginEcho { get; } = Database.Id();
		internal readonly ClientWebSocket Socket = new();
		internal readonly CancellationTokenSource Closed = new();
		internal readonly SemaphoreSlim SendLock = new(1);
		internal readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> Pending = new();

		internal async Task<JsonObject> CallAsync(string action, JsonObject parameters, CancellationToken token, string? handshake = null) {
			using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, Closed.Token);
			deadline.CancelAfter(TimeSpan.FromSeconds(15));
			string echo = handshake ?? Database.Id();
			var result = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
			Pending[echo] = result;
			try {
				byte[] frame = Encoding.UTF8.GetBytes(new JsonObject { ["action"] = action, ["params"] = parameters.DeepClone(), ["echo"] = echo }.ToJsonString());
				await SendLock.WaitAsync(deadline.Token);
				try {
					await Socket.SendAsync(frame.AsMemory(), WebSocketMessageType.Text, true, deadline.Token);
				}
				finally {
					SendLock.Release();
				}
				return await result.Task.WaitAsync(deadline.Token);
			}
			finally {
				Pending.TryRemove(echo, out _);
			}
		}

		public void Dispose() {
			Closed.Cancel();
			Socket.Dispose();
			SendLock.Dispose();
			Closed.Dispose();
		}
	}

	private static string? Field(JsonObject? node, string key) {
		return node?[key]?.ToString();
	}

	private static string? Token(JsonObject settings, string bot) {
		string? variable = Field(settings, "TokenEnv");
		string? token = string.IsNullOrEmpty(variable) ? null : Environment.GetEnvironmentVariable(variable);
		string? path = Field(settings, "NapCatConfigPath");
		if (!string.IsNullOrEmpty(token) || string.IsNullOrEmpty(path)) {
			return token;
		}
		if (Directory.Exists(path)) {
			path = Path.Combine(path, $"onebot11_{bot}.json");
		}
		JsonObject? network = JsonNode.Parse(File.ReadAllText(path))?["network"]?.AsObject();
		JsonArray? servers = network?.FirstOrDefault(pair => pair.Key.Equals("websocketServers", StringComparison.OrdinalIgnoreCase)).Value?.AsArray();
		Uri? endpoint = Uri.TryCreate(Field(settings, "Endpoint"), UriKind.Absolute, out Uri? parsed) ? parsed : null;
		return servers?.FirstOrDefault(server => (bool?)server?["enable"] != false && (server?["port"] is null || server["port"]!.ToString() == endpoint?.Port.ToString()))?["token"]?.ToString();
	}

	public Task StartAsync(ChannelContext context, CancellationToken cancellation_token) {
		cancellation_token.ThrowIfCancellationRequested();
		Blobs = context.Blobs;
		if (context.Settings["QQ"]?["AllowedActions"] is JsonArray custom_actions) {
			var set = new HashSet<string>(DefaultAllowedActions, StringComparer.Ordinal);
			foreach (JsonNode? item in custom_actions) {
				if (item?.ToString() is { Length: > 0 } action_name) {
					set.Add(action_name);
				}
			}
			AllowedActions = set;
		}
		lock (Sync) {
			if (Lifetime is null) {
				Lifetime = new();
				Status = new("reconnecting", "正在连接");
				Worker = RunAsync(context, Lifetime.Token);
			}
		}
		return Task.CompletedTask;
	}

	/// <summary>连接并验证登录态，断线后按指数退避自动重连。</summary>
	private async Task RunAsync(ChannelContext context, CancellationToken token) {
		int backoff_seconds = 1;
		while (!token.IsCancellationRequested) {
			using var link = new Connection();
			using CancellationTokenRegistration shutdown = token.Register(link.Closed.Cancel);
			lock (Sync) {
				Current = link;
			}
			try {
				JsonObject settings = context.Settings["QQ"]?.AsObject() ?? throw new InvalidDataException("缺少通道配置");
				string bot = Field(settings, "BotId") ?? throw new InvalidDataException("缺少 BotId");
				string? secret = Token(settings, bot);
				if (!string.IsNullOrEmpty(secret)) {
					link.Socket.Options.SetRequestHeader("Authorization", "Bearer " + secret);
				}
				await link.Socket.ConnectAsync(new Uri(Field(settings, "Endpoint") ?? throw new InvalidDataException("缺少 Endpoint")), link.Closed.Token);
				Task reader = ReceiveAsync(link, context, bot);
				try {
					JsonObject login = await link.CallAsync("get_login_info", [], link.Closed.Token, link.LoginEcho);
					if (!Success(login) || login["data"]?["user_id"]?.ToString() != bot) {
						throw new InvalidDataException("登录身份验证失败");
					}
					backoff_seconds = 1;
					await reader;
				}
				finally {
					link.Closed.Cancel();
					try {
						await reader;
					}
					catch (OperationCanceledException) {
						// Preserve original login/connection error instead of masking it with reader cancellation.
					}
					catch (WebSocketException) {
						// Ignore transport close error during reader teardown.
					}
				}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested) {
				break;
			}
			catch (OperationCanceledException) when (Status.State == "reconnecting" && Status.LastError is null) {
				backoff_seconds = 1;
			}
			catch (Exception error) {
				Status = new("reconnecting", $"等待重连（{backoff_seconds}s 后）", last_error: error.Message);
			}
			finally {
				lock (Sync) {
					Current = null;
				}
			}
			if (!token.IsCancellationRequested) {
				await Task.Delay(TimeSpan.FromSeconds(backoff_seconds), token);
				backoff_seconds = Math.Min(30, backoff_seconds * 2);
			}
		}
	}

	private async Task ReceiveAsync(Connection link, ChannelContext context, string bot) {
		byte[] buffer = new byte[8192];
		try {
			while (true) {
				using var frame = new MemoryStream();
				ValueWebSocketReceiveResult part;
				do {
					part = await link.Socket.ReceiveAsync(buffer.AsMemory(), link.Closed.Token);
					if (part.MessageType == WebSocketMessageType.Close) {
						throw new IOException("连接已关闭");
					}
					frame.Write(buffer, 0, part.Count);
				} while (!part.EndOfMessage);
				JsonObject data = JsonNode.Parse(frame.ToArray())!.AsObject();
				if (data["echo"]?.ToString() is string echo && link.Pending.TryGetValue(echo, out TaskCompletionSource<JsonObject>? result)) {
					if (echo == link.LoginEcho && Success(data) && data["data"]?["user_id"]?.ToString() == bot) {
						string nick = data["data"]?["nickname"]?.ToString() ?? bot;
						Status = new("connected", $"QQ {nick} ({bot}) 已连接", DateTimeOffset.UtcNow);
					}
					result.TrySetResult(data);
				}
				else if (Status.State == "connected" && data["post_type"]?.ToString() == "message" && data["self_id"]?.ToString() == bot && data["user_id"]?.ToString() is string user && user != bot) {
					await AppendAsync(context, data, user, link.Closed.Token);
				}
			}
		}
		finally {
			link.Closed.Cancel();
		}
	}

	private static string ExtractSegments(JsonNode? message, JsonNode? raw_message) {
		if (message is not JsonArray segments) {
			return (message ?? raw_message)?.ToString() ?? "";
		}
		var parts = new List<string>();
		foreach (JsonNode? segment in segments) {
			string? kind = segment?["type"]?.ToString();
			JsonObject? payload = segment?["data"] as JsonObject;
			switch (kind) {
			case "text":
				string? t = payload?["text"]?.ToString();
				if (!string.IsNullOrEmpty(t)) {
					parts.Add(t);
				}
				break;
			case "at":
				string? qq = payload?["qq"]?.ToString();
				if (!string.IsNullOrEmpty(qq)) {
					parts.Add($"[@{qq}]");
				}
				break;
			case "image":
				string? file = payload?["file"]?.ToString() ?? payload?["url"]?.ToString();
				parts.Add(string.IsNullOrWhiteSpace(file) ? "[图片]" : $"[图片: {Path.GetFileName(file)}]");
				break;
			case "file":
				string? name = payload?["name"]?.ToString() ?? payload?["file"]?.ToString();
				parts.Add(string.IsNullOrWhiteSpace(name) ? "[文件]" : $"[文件: {name}]");
				break;
			case "face":
				parts.Add("[表情]");
				break;
			case "reply":
				string? reply_id = payload?["id"]?.ToString();
				if (!string.IsNullOrEmpty(reply_id)) {
					parts.Add($"[引用消息:{reply_id}]");
				}
				break;
			}
		}
		return string.Concat(parts);
	}

	/// <summary>把 OneBot11 消息事件路由到已绑定的私聊或已登记群聊会话，并尝试下载入站图片/文件附件。</summary>
	private async Task AppendAsync(ChannelContext context, JsonObject data, string user, CancellationToken token) {
		string? conversation_id = data["message_type"]?.ToString() switch {
			"private" => context.Router.ResolvePrivate(ChannelType, ChannelId, user),
			"group" => data["group_id"]?.ToString() is { Length: > 0 } gid ? context.Router.ResolveGroup(ChannelType, gid) : null,
			_ => null
		};
		if (conversation_id is null) {
			return;
		}
		string? display = data["sender"]?["card"]?.ToString();
		if (string.IsNullOrWhiteSpace(display)) {
			display = data["sender"]?["nickname"]?.ToString();
		}
		string text = ExtractSegments(data["message"], data["raw_message"]);
		List<Upload> uploads = await DownloadInboundMediaAsync(data["message"], token);
		if (string.IsNullOrWhiteSpace(text) && uploads.Count == 0) {
			return;
		}
		context.Inbound.AppendInbound(conversation_id, ChannelType, ChannelId, user, string.IsNullOrWhiteSpace(display) ? user : display, text, data["message_id"]?.ToString(), uploads);
	}

	private static async Task<List<Upload>> DownloadInboundMediaAsync(JsonNode? message, CancellationToken token) {
		var uploads = new List<Upload>();
		if (message is not JsonArray segments) {
			return uploads;
		}
		foreach (JsonNode? segment in segments) {
			string? kind = segment?["type"]?.ToString();
			if (kind is not ("image" or "file")) {
				continue;
			}
			JsonObject? payload = segment?["data"] as JsonObject;
			string? url = payload?["url"]?.ToString() ?? payload?["file"]?.ToString();
			if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https")) {
				continue;
			}
			try {
				using HttpResponseMessage response = await MediaHttp.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
				if (!response.IsSuccessStatusCode) {
					continue;
				}
				if (response.Content.Headers.ContentLength is long len && len > MAX_INBOUND_MEDIA_BYTES) {
					continue;
				}
				await using Stream stream = await response.Content.ReadAsStreamAsync(token);
				using var buffer = new MemoryStream();
				byte[] chunk = new byte[16 * 1024];
				int read;
				bool too_large = false;
				while ((read = await stream.ReadAsync(chunk, token)) > 0) {
					if (buffer.Length + read > MAX_INBOUND_MEDIA_BYTES) {
						too_large = true;
						break;
					}
					buffer.Write(chunk, 0, read);
				}
				if (too_large || buffer.Length == 0) {
					continue;
				}
				string mime = response.Content.Headers.ContentType?.MediaType ?? (kind == "image" ? "image/jpeg" : "application/octet-stream");
				string raw_name = payload?["name"]?.ToString() ?? Path.GetFileName(uri.AbsolutePath);
				string name = string.IsNullOrWhiteSpace(raw_name) ? (kind == "image" ? "qq-image.jpg" : "qq-file.bin") : raw_name;
				uploads.Add(new Upload(name, mime, buffer.ToArray()));
			}
			catch {
				// Fallback gracefully to text placeholder when external media URL is unreachable.
			}
		}
		return uploads;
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
			if (Current is not null) {
				Status = new("reconnecting", "正在重连");
				Current.Closed.Cancel();
			}
		}
		return Task.CompletedTask;
	}

	public ChannelStatus GetStatus() {
		return Status;
	}

	private Connection? Active() {
		lock (Sync) {
			return Status.State == "connected" ? Current : null;
		}
	}

	private static bool Success(JsonObject reply) {
		return reply["status"]?.ToString() == "ok" && reply["retcode"]?.ToString() == "0";
	}

	/// <summary>发送文字与图片附件到指定 QQ 私聊或群聊，并返回投递回执。</summary>
	public async Task<DeliveryReceipt> SendAsync(OutboundMessage message, CancellationToken cancellation_token) {
		Connection? link = Active();
		if (link is null) {
			return new("failed", null, "通道离线", "offline");
		}
		string target = message.TargetAddress;
		bool group = target.StartsWith("group:", StringComparison.Ordinal);
		string number = group ? target[6..] : target.StartsWith("private:", StringComparison.Ordinal) ? target[8..] : target;
		if (!long.TryParse(number, out long id)) {
			return new("failed", null, "地址无效", target);
		}
		try {
			JsonObject payload = new() { [group ? "group_id" : "user_id"] = id };
			var segments = new JsonArray();
			if (!string.IsNullOrEmpty(message.Text)) {
				segments.Add(new JsonObject { ["type"] = "text", ["data"] = new JsonObject { ["text"] = message.Text } });
			}
			IBlobStore? blobs = Blobs;
			if (blobs is not null) {
				foreach (Attachment att in message.Attachments.Where(item => item.Kind == "image" && item.StoragePath is not null)) {
					string file = blobs.ResolvePath(att.StoragePath!);
					if (File.Exists(file)) {
						string b64 = Convert.ToBase64String(await File.ReadAllBytesAsync(file, cancellation_token));
						segments.Add(new JsonObject { ["type"] = "image", ["data"] = new JsonObject { ["file"] = "base64://" + b64 } });
					}
				}
			}
			if (segments.Count > 1 || (segments.Count == 1 && message.Attachments.Count > 0)) {
				payload["message"] = segments;
			}
			else {
				payload["message"] = message.Text;
				payload["auto_escape"] = true;
			}
			JsonObject reply = await link.CallAsync(group ? "send_group_msg" : "send_private_msg", payload, cancellation_token);
			if (!Success(reply)) {
				return new("failed", null, "平台拒绝", reply.ToJsonString());
			}
			string? platform_id = reply["data"]?["message_id"]?.ToString();
			return platform_id is null ? new("uncertain", null, "平台未返回消息编号", null) : new("accepted", platform_id, "平台已接收", null);
		}
		catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException) {
			return new("uncertain", null, "未收到平台确认", error.Message);
		}
	}

	public IReadOnlyList<ToolDefinition> GetTools() {
		return [new() { Name = "qq_call", Provider = Name, Category = "channel", Description = "调用白名单内的 OneBot11 安全动作", InputSchema = JsonNode.Parse("""{"type":"object","properties":{"action":{"type":"string"},"parameters":{"type":"object"}},"required":["action","parameters"]}""")!.AsObject(), DeniedRoles = ["guest"] }];
	}

	public async Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		string action = arguments.Required("action");
		if (!AllowedActions.Contains(action)) {
			throw new DomainError(403, "FORBIDDEN", $"OneBot11 动作 {action} 不在安全白名单内");
		}
		Connection link = Active() ?? throw new InvalidOperationException("通道离线");
		JsonObject parameters = arguments["parameters"]?.AsObject() ?? new JsonObject();
		return await link.CallAsync(action, parameters, cancellation_token);
	}
}
