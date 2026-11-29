using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mio.Desktop.Services;

/// <summary>ProjectMio 本机 REST 客户端：自动通过 tray.secret 换取会话 Cookie 并附带同源 Origin 头。</summary>
public sealed class MioApiClient : IDisposable {
	private static readonly JsonSerializerOptions JsonOptions = new() {
		PropertyNameCaseInsensitive = true
	};

	private readonly HostConfigInfo Config;
	private readonly HttpClient Client;
	private readonly SemaphoreSlim AuthLock = new(1, 1);
	private readonly string CacheDir;
	private bool Authenticated;

	public CookieContainer Cookies { get; } = new();
	public Uri BaseUri { get; }

	public MioApiClient(HostConfigInfo config) {
		Config = config;
		BaseUri = new Uri(config.BaseUrl);
		var handler = new HttpClientHandler {
			CookieContainer = Cookies,
			AllowAutoRedirect = true
		};
		Client = new HttpClient(handler) {
			BaseAddress = BaseUri,
			Timeout = TimeSpan.FromSeconds(30)
		};
		CacheDir = Path.Combine(
			Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
			"ProjectMio",
			"DesktopCache",
			"attachments");
		Directory.CreateDirectory(CacheDir);
	}

	public async Task<bool> ProbeHostAsync(CancellationToken ct = default) {
		try {
			using HttpResponseMessage response = await Client.GetAsync("/api/auth/bootstrap-status", ct);
			return response.IsSuccessStatusCode;
		}
		catch {
			return false;
		}
	}

	public async Task<bool> EnsureAuthenticatedAsync(bool force = false, CancellationToken ct = default) {
		if (Authenticated && !force) {
			return true;
		}

		await AuthLock.WaitAsync(ct);
		try {
			if (Authenticated && !force) {
				return true;
			}

			string secretFile = Path.Combine(Config.StateDirectory, "tray.secret");
			if (!File.Exists(secretFile)) {
				Authenticated = false;
				return false;
			}

			string secret = (await File.ReadAllTextAsync(secretFile, ct)).Trim();
			using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/tray-ticket");
			req.Headers.Add("X-Mio-Tray-Secret", secret);
			req.Headers.Add("Origin", Config.BaseUrl);
			using HttpResponseMessage ticketResp = await Client.SendAsync(req, ct);
			if (!ticketResp.IsSuccessStatusCode) {
				Authenticated = false;
				return false;
			}

			JsonObject? ticket = await ticketResp.Content.ReadFromJsonAsync<JsonObject>(JsonOptions, ct);
			string? loginUrl = ticket?["login_url"]?.ToString();
			if (string.IsNullOrWhiteSpace(loginUrl)) {
				Authenticated = false;
				return false;
			}

			using HttpResponseMessage redeem = await Client.GetAsync(loginUrl, ct);
			Authenticated = redeem.IsSuccessStatusCode;
			return Authenticated;
		}
		catch {
			Authenticated = false;
			return false;
		}
		finally {
			AuthLock.Release();
		}
	}

	private async Task<HttpResponseMessage> SendAuthedAsync(Func<HttpRequestMessage> requestFactory, CancellationToken ct = default) {
		if (!await EnsureAuthenticatedAsync(false, ct)) {
			throw new InvalidOperationException("无法与本机 Mio.Host 建立鉴权会话（请确认服务端已运行）。");
		}

		using HttpRequestMessage firstReq = requestFactory();
		AddOriginIfMutating(firstReq);
		HttpResponseMessage resp = await Client.SendAsync(firstReq, ct);
		if (resp.StatusCode == HttpStatusCode.Unauthorized) {
			resp.Dispose();
			if (!await EnsureAuthenticatedAsync(true, ct)) {
				throw new InvalidOperationException("会话已失效且重新鉴权失败。");
			}
			using HttpRequestMessage retryReq = requestFactory();
			AddOriginIfMutating(retryReq);
			resp = await Client.SendAsync(retryReq, ct);
		}
		return resp;
	}

	private void AddOriginIfMutating(HttpRequestMessage req) {
		if (req.Method != HttpMethod.Get && req.Method != HttpMethod.Head && req.Method != HttpMethod.Options) {
			if (!req.Headers.Contains("Origin")) {
				req.Headers.Add("Origin", Config.BaseUrl);
			}
		}
	}

	public async Task<HostStatusResponse?> GetStatusAsync(CancellationToken ct = default) {
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Get, "/api/status"), ct);
		if (!resp.IsSuccessStatusCode) {
			return null;
		}
		return await resp.Content.ReadFromJsonAsync<HostStatusResponse>(JsonOptions, ct);
	}

	public async Task<List<ConversationItem>> GetConversationsAsync(CancellationToken ct = default) {
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Get, "/api/conversations"), ct);
		resp.EnsureSuccessStatusCode();
		ConversationListResponse? data = await resp.Content.ReadFromJsonAsync<ConversationListResponse>(JsonOptions, ct);
		return data?.Items ?? [];
	}

	public async Task<MessagePageResponse> GetMessagesAsync(
		string conversationId,
		string? before = null,
		int limit = 50,
		string? query = null,
		CancellationToken ct = default) {
		var sb = new StringBuilder($"/api/conversations/{Uri.EscapeDataString(conversationId)}/messages?limit={limit}");
		if (!string.IsNullOrWhiteSpace(before)) {
			sb.Append("&before=").Append(Uri.EscapeDataString(before));
		}
		if (!string.IsNullOrWhiteSpace(query)) {
			sb.Append("&q=").Append(Uri.EscapeDataString(query));
		}
		string url = sb.ToString();
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct);
		resp.EnsureSuccessStatusCode();
		return await resp.Content.ReadFromJsonAsync<MessagePageResponse>(JsonOptions, ct) ?? new MessagePageResponse();
	}

	public async Task<MioMessage?> SendMessageAsync(
		string conversationId,
		string clientMsgId,
		string? text,
		string? replyToMessageId = null,
		IReadOnlyList<string>? filePaths = null,
		CancellationToken ct = default) {
		string url = $"/api/conversations/{Uri.EscapeDataString(conversationId)}/messages";

		if (filePaths is null || filePaths.Count == 0) {
			var payload = new JsonObject {
				["client_msg_id"] = clientMsgId,
				["text"] = text ?? string.Empty
			};
			if (!string.IsNullOrWhiteSpace(replyToMessageId)) {
				payload["reply_to_message_id"] = replyToMessageId;
			}
			string json = payload.ToJsonString();
			using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Post, url) {
				Content = new StringContent(json, Encoding.UTF8, "application/json")
			}, ct);
			resp.EnsureSuccessStatusCode();
			SendMessageResponse? result = await resp.Content.ReadFromJsonAsync<SendMessageResponse>(JsonOptions, ct);
			return result?.Message;
		}

		// Read files into memory once so retry on 401 works cleanly.
		var fileBuffers = new List<(string Name, byte[] Bytes)>();
		foreach (string path in filePaths) {
			if (File.Exists(path)) {
				fileBuffers.Add((Path.GetFileName(path), await File.ReadAllBytesAsync(path, ct)));
			}
		}

		using HttpResponseMessage multipartResp = await SendAuthedAsync(() => {
			var form = new MultipartFormDataContent();
			form.Add(new StringContent(clientMsgId), "client_msg_id");
			if (!string.IsNullOrEmpty(text)) {
				form.Add(new StringContent(text), "text");
			}
			if (!string.IsNullOrWhiteSpace(replyToMessageId)) {
				form.Add(new StringContent(replyToMessageId), "reply_to_message_id");
			}
			foreach ((string name, byte[] bytes) in fileBuffers) {
				var content = new ByteArrayContent(bytes);
				content.Headers.ContentType = new MediaTypeHeaderValue(GuessMimeType(name));
				form.Add(content, "files", name);
			}
			return new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
		}, ct);
		multipartResp.EnsureSuccessStatusCode();
		SendMessageResponse? multiResult = await multipartResp.Content.ReadFromJsonAsync<SendMessageResponse>(JsonOptions, ct);
		return multiResult?.Message;
	}

	public async Task<string?> EnsureAttachmentCachedAsync(MioAttachment attachment, CancellationToken ct = default) {
		if (!attachment.BlobAvailable || string.IsNullOrWhiteSpace(attachment.AttachmentId)) {
			return null;
		}
		string ext = Path.GetExtension(attachment.OriginalName);
		if (string.IsNullOrWhiteSpace(ext)) {
			ext = attachment.Kind == "image" ? ".png" : ".bin";
		}
		string safeId = string.Concat(attachment.AttachmentId.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'));
		string localPath = Path.Combine(CacheDir, safeId + ext);
		if (File.Exists(localPath) && new FileInfo(localPath).Length > 0) {
			return localPath;
		}

		string url = string.IsNullOrWhiteSpace(attachment.Url)
			? $"/api/attachments/{Uri.EscapeDataString(attachment.AttachmentId)}"
			: attachment.Url;
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct);
		if (!resp.IsSuccessStatusCode) {
			return null;
		}
		byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct);
		await File.WriteAllBytesAsync(localPath, bytes, ct);
		return localPath;
	}

	public async Task<bool> RetryDeliveryAsync(string deliveryId, CancellationToken ct = default) {
		string url = $"/api/deliveries/{Uri.EscapeDataString(deliveryId)}/retry";
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Post, url), ct);
		return resp.IsSuccessStatusCode;
	}

	public async Task<ApprovalsResponse> GetApprovalsAsync(CancellationToken ct = default) {
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Get, "/api/approvals?status=pending&limit=50"), ct);
		if (!resp.IsSuccessStatusCode) {
			return new ApprovalsResponse();
		}
		return await resp.Content.ReadFromJsonAsync<ApprovalsResponse>(JsonOptions, ct) ?? new ApprovalsResponse();
	}

	public async Task<bool> ResolveApprovalAsync(string approvalId, string decision, CancellationToken ct = default) {
		string url = $"/api/approvals/{Uri.EscapeDataString(approvalId)}/resolve";
		string json = new JsonObject { ["decision"] = decision }.ToJsonString();
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Post, url) {
			Content = new StringContent(json, Encoding.UTF8, "application/json")
		}, ct);
		return resp.IsSuccessStatusCode;
	}

	public async Task<bool> CreateAutoWindowAsync(int durationMinutes, string reason, CancellationToken ct = default) {
		string json = new JsonObject {
			["duration_minutes"] = durationMinutes,
			["scope"] = "all_tools",
			["reason"] = reason
		}.ToJsonString();
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Post, "/api/approvals/auto-window") {
			Content = new StringContent(json, Encoding.UTF8, "application/json")
		}, ct);
		return resp.IsSuccessStatusCode;
	}

	public async Task<bool> RevokeAutoWindowAsync(CancellationToken ct = default) {
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Delete, "/api/approvals/auto-window"), ct);
		return resp.IsSuccessStatusCode;
	}

	public async Task<TraceDetail?> GetTraceAsync(string traceId, CancellationToken ct = default) {
		string url = $"/api/traces/{Uri.EscapeDataString(traceId)}";
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct);
		if (!resp.IsSuccessStatusCode) {
			return null;
		}
		return await resp.Content.ReadFromJsonAsync<TraceDetail>(JsonOptions, ct);
	}

	public async Task<bool> ToggleChannelAsync(string channelId, bool enabled, CancellationToken ct = default) {
		string url = $"/api/channels/{Uri.EscapeDataString(channelId)}/toggle";
		string json = new JsonObject { ["enabled"] = enabled }.ToJsonString();
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Post, url) {
			Content = new StringContent(json, Encoding.UTF8, "application/json")
		}, ct);
		return resp.IsSuccessStatusCode;
	}

	public async Task<bool> ReconnectChannelAsync(string channelId, CancellationToken ct = default) {
		string url = $"/api/channels/{Uri.EscapeDataString(channelId)}/reconnect";
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Post, url), ct);
		return resp.IsSuccessStatusCode;
	}

	public async Task<bool> RestartKernelAsync(CancellationToken ct = default) {
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Post, "/api/control/restart-kernel"), ct);
		return resp.IsSuccessStatusCode;
	}

	public async Task<bool> RestartHostAsync(CancellationToken ct = default) {
		using HttpResponseMessage resp = await SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Post, "/api/control/restart-host"), ct);
		return resp.IsSuccessStatusCode;
	}

	public async Task OpenWebUiAsync(CancellationToken ct = default) {
		string secretFile = Path.Combine(Config.StateDirectory, "tray.secret");
		if (File.Exists(secretFile)) {
			try {
				using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/tray-ticket");
				req.Headers.Add("X-Mio-Tray-Secret", (await File.ReadAllTextAsync(secretFile, ct)).Trim());
				req.Headers.Add("Origin", Config.BaseUrl);
				using HttpResponseMessage resp = await Client.SendAsync(req, ct);
				if (resp.IsSuccessStatusCode) {
					JsonObject? ticket = await resp.Content.ReadFromJsonAsync<JsonObject>(JsonOptions, ct);
					string? loginUrl = ticket?["login_url"]?.ToString();
					if (!string.IsNullOrWhiteSpace(loginUrl)) {
						OpenExternal(loginUrl);
						return;
					}
				}
			}
			catch {
				// Fall back to base URL.
			}
		}
		OpenExternal(Config.BaseUrl + "/");
	}

	public static void OpenExternal(string target) {
		Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
	}

	private static string GuessMimeType(string fileName) {
		return Path.GetExtension(fileName).ToLowerInvariant() switch {
			".png" => "image/png",
			".jpg" or ".jpeg" => "image/jpeg",
			".webp" => "image/webp",
			".gif" => "image/gif",
			".pdf" => "application/pdf",
			".txt" or ".md" or ".log" => "text/plain",
			".json" => "application/json",
			_ => "application/octet-stream"
		};
	}

	public void Dispose() {
		Client.Dispose();
		AuthLock.Dispose();
	}
}
