using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Mio.Core.Domain;
using Mio.Core.Security;
using Mio.Core.Storage;
using Xunit;

namespace Mio.Tests;

public sealed class IntegrationTests {
	private static async Task<JsonObject> Body(HttpResponseMessage response) {
		return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
	}

	[Fact]
	public async Task AuthRolesCookieOriginsAndEpoch() {
		await using var host = new TestHost();
		using HttpClient public_client = host.Client();
		Assert.Equal(HttpStatusCode.Unauthorized, (await public_client.GetAsync("/api/auth/me")).StatusCode);
		Assert.False((bool)(await Body(await public_client.GetAsync("/api/auth/bootstrap-status")))["has_root"]!);
		using HttpClient root = await host.LoginAsync("root");
		using HttpClient owner = await host.LoginAsync("owner");
		using HttpClient guest = await host.LoginAsync("guest");
		using HttpClient trusted = await host.LoginAsync("trusted");
		Assert.Equal(HttpStatusCode.Forbidden, (await trusted.GetAsync("/api/tools")).StatusCode);
		Assert.Equal(HttpStatusCode.OK, (await trusted.GetAsync("/api/status")).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync("/api/status")).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/admin/overview")).StatusCode);
		Assert.False((bool)(await Body(await root.GetAsync("/api/conversations")))["items"]!.AsArray().Single(item => (string?)item?["conversation_id"] == "conv:owner")!["can_send"]!);
		JsonObject me = await Body(await guest.GetAsync("/api/auth/me"));
		Assert.Equal("guest", (string?)me["role"]);
		Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync("/api/conversations/conv:owner/messages")).StatusCode);
		string id = me.Required("account_id");
		(await root.PatchAsJsonAsync("/api/admin/accounts/" + id, new { Disabled = true }, Database.Json)).EnsureSuccessStatusCode();
		JsonObject error = await Body(await guest.GetAsync("/api/auth/me"));
		Assert.Equal("UNAUTHENTICATED", (string?)error["error"]?["code"]);
		Assert.True(error["error"]!.AsObject().ContainsKey("details"));
		using HttpClient foreign = host.Client();
		foreign.DefaultRequestHeaders.Remove("Origin");
		Assert.Equal(HttpStatusCode.Forbidden, (await foreign.PostAsJsonAsync("/api/auth/login", new { Username = "owner", Password = "test password" }, Database.Json)).StatusCode);
		foreign.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
		foreign.DefaultRequestHeaders.Add("Origin", "https://mio.example");
		HttpResponseMessage login = await foreign.PostAsJsonAsync("/api/auth/login", new { Username = "owner", Password = "test password" }, Database.Json);
		string cookie = Assert.Single(login.Headers.GetValues("Set-Cookie"));
		foreach (string value in new[] { "mio_session=", "path=/", "httponly", "samesite=lax", "secure" }) {
			Assert.Contains(value, cookie, StringComparison.OrdinalIgnoreCase);
		}
		Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync("/api/auth/logout", null)).StatusCode);
		Assert.Equal(HttpStatusCode.Unauthorized, (await owner.GetAsync("/api/auth/me")).StatusCode);
	}

	[Fact]
	public async Task TrayRequiresDirectPeerAndConsumesTicketOnlyOnce() {
		await using var host = new TestHost();
		host.CreateAccount("owner");
		using HttpClient client = host.Client();
		Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/auth/tray-ticket", null)).StatusCode);
		client.DefaultRequestHeaders.Add("X-Mio-Tray-Secret", host.Secret.Text);
		foreach (string header in new[] { "X-Forwarded-For", "X-Forwarded-Proto", "X-Forwarded-Host", "Forwarded", "Via", "X-Real-IP", "Test-Remote" }) {
			string value = header switch {
				"Via" => "1.1 localhost",
				"Forwarded" => "for=127.0.0.1",
				"X-Forwarded-Proto" => "http",
				"X-Forwarded-Host" => "localhost",
				_ => "127.0.0.1"
			};
			client.DefaultRequestHeaders.Add(header, value);
			Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/auth/tray-ticket", null)).StatusCode);
			client.DefaultRequestHeaders.Remove(header);
		}
		string url = (await Body(await client.PostAsync("/api/auth/tray-ticket", null))).Required("login_url");
		string path = new Uri(url).AbsolutePath;
		client.DefaultRequestHeaders.Add("X-Forwarded-For", "127.0.0.1");
		Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
		client.DefaultRequestHeaders.Remove("X-Forwarded-For");
		Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync(path)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
		Assert.Equal("owner", (await Body(await client.GetAsync("/api/auth/me"))).Required("role"));
		url = (await Body(await client.PostAsync("/api/auth/tray-ticket", null))).Required("login_url");
		host.Clock.Instant = host.Clock.Instant.AddMinutes(2);
		Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(new Uri(url).AbsolutePath)).StatusCode);
	}

	[Fact]
	public async Task MessageIdempotencySearchCursorAndAttachments() {
		await using var host = new TestHost();
		using HttpClient owner = await host.LoginAsync("owner");
		const string path = "/api/conversations/conv:owner/messages";
		string key = Database.Id();
		var first = new { ClientMsgId = key, Text = "identical text" };
		HttpResponseMessage accepted = await owner.PostAsJsonAsync(path, first, Database.Json);
		Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
		JsonObject original = await Body(accepted);
		HttpResponseMessage replay = await owner.PostAsJsonAsync(path, first, Database.Json);
		Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
		Assert.True((bool)(await Body(replay))["deduplicated"]!);
		Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(path, new { ClientMsgId = key, Text = "changed" }, Database.Json)).StatusCode);
		Assert.Equal(HttpStatusCode.Accepted, (await owner.PostAsJsonAsync(path, new { ClientMsgId = Database.Id(), Text = first.Text }, Database.Json)).StatusCode);
		JsonObject page = await Body(await owner.GetAsync(path + "?q=identical&limit=1"));
		Assert.True((bool)page["has_more"]!);
		JsonObject previous = await Body(await owner.GetAsync(path + "?before=" + page.Required("next_cursor")));
		Assert.Equal((string?)original["message"]?["message_id"], (string?)previous["items"]?[0]?["message_id"]);
		Assert.Equal(HttpStatusCode.Accepted, (await owner.PostAsJsonAsync(path, new { ClientMsgId = Database.Id(), Text = "昨晚买了瓶橘子汽水" }, Database.Json)).StatusCode);
		JsonObject cjk = await Body(await owner.GetAsync(path + "?q=" + Uri.EscapeDataString("汽水")));
		Assert.Single(cjk["items"]!.AsArray());
		using var form = new MultipartFormDataContent();
		form.Add(new StringContent(Database.Id()), "client_msg_id");
		form.Add(new ByteArrayContent("sample attachment"u8.ToArray()), "files", "sample.txt");
		JsonObject uploaded = await Body(await owner.PostAsync(path, form));
		string url = (string)uploaded["message"]!["attachments"]![0]!["url"]!;
		Assert.Equal("sample attachment", await owner.GetStringAsync(url));
		using HttpClient guest = await host.LoginAsync("guest");
		Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync(url)).StatusCode);
		using SqlSession session = host.Db.Open();
		session.Execute("UPDATE attachments SET storage_path=NULL");
		Assert.Equal(HttpStatusCode.Gone, (await owner.GetAsync(url)).StatusCode);
	}

	[Fact]
	public async Task ApprovalsRequireAdminAndHonorWindowScopeExpiryAndRevocation() {
		await using var host = new TestHost();
		using HttpClient owner = await host.LoginAsync("owner");
		using HttpClient guest = await host.LoginAsync("guest");
		ApprovalService service = host.Services.GetRequiredService<ApprovalService>();
		JsonObject Request(bool read) {
			return service.Request(null, "test_tool", [], "测试", "外部操作", read, host.Clock.Instant.AddMinutes(3));
		}
		async Task<JsonObject> OpenWindow(string scope) {
			HttpResponseMessage response = await owner.PostAsJsonAsync("/api/approvals/auto-window", new { DurationMinutes = 1, Scope = scope, Reason = "测试窗口" }, Database.Json);
			Assert.Equal(HttpStatusCode.Created, response.StatusCode);
			return await Body(response);
		}
		JsonObject pending = Request(true);
		string path = "/api/approvals/" + pending.Required("approval_id") + "/resolve";
		Assert.Equal(HttpStatusCode.Forbidden, (await guest.PostAsJsonAsync(path, new { Decision = "approve" }, Database.Json)).StatusCode);
		Assert.Equal("denied", (await Body(await owner.PostAsJsonAsync(path, new { Decision = "deny" }, Database.Json))).Required("status"));
		Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(path, new { Decision = "approve" }, Database.Json)).StatusCode);
		string second = Request(true).Required("approval_id");
		JsonObject approved = await Body(await owner.PostAsJsonAsync("/api/approvals/" + second + "/resolve", new { Decision = "approve" }, Database.Json));
		Assert.Equal("approved", approved.Required("status"));
		JsonObject window = await OpenWindow("territory_external_readonly");
		JsonObject automatic = Request(true);
		Assert.Equal("auto_approved", automatic.Required("status"));
		Assert.Equal(window.Required("window_id"), automatic.Required("auto_window_id"));
		Assert.Equal("pending", Request(false).Required("status"));
		host.Clock.Instant = host.Clock.Instant.AddMinutes(1);
		Assert.Equal("pending", Request(true).Required("status"));
		await OpenWindow("all_tools");
		Assert.Equal("auto_approved", Request(false).Required("status"));
		Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync("/api/approvals/auto-window")).StatusCode);
		Assert.Equal("pending", Request(false).Required("status"));
		host.Clock.Instant = host.Clock.Instant.AddMinutes(3);
		JsonObject expired = await Body(await owner.GetAsync("/api/approvals?status=expired"));
		Assert.NotEmpty(expired["items"]!.AsArray());
	}

	[Fact]
	public async Task ConfigHotReloadChangesQuotaAndBootsWithoutChannelPlugins() {
		await using var host = new TestHost();
		using HttpClient owner = await host.LoginAsync("owner");
		JsonObject guest = host.CreateAccount("guest");
		Assert.Empty((await Body(await owner.GetAsync("/api/channels")))["items"]!.AsArray());
		QuotaService quota = host.Services.GetRequiredService<QuotaService>();
		string account = guest.Required("account_id");
		Assert.True(quota.TryRecord("chat", account));
		JsonObject updated = await Body(await owner.PatchAsJsonAsync("/api/config", new { Quotas = new { GuestSharedPoolDaily = 1 }, Chat = new { DebounceMs = 2345 } }, Database.Json));
		Assert.Equal(2345, (int?)updated["chat"]?["debounce_ms"]);
		Assert.Equal(4000, (int?)updated["chat"]?["max_debounce_ms"]);
		Assert.False(quota.TryRecord("chat", account));
		host.Clock.Instant = host.Clock.Instant.AddDays(1);
		Assert.True(quota.TryRecord("chat", account));
		foreach (string route in new[] { "memory/consolidate-now", "initiative/trigger-now", "control/restart-kernel" }) {
			HttpResponseMessage response = await owner.PostAsync("/api/" + route, null);
			Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
			Assert.Equal("ENGINE_UNAVAILABLE", (string?)(await Body(response))["error"]?["code"]);
		}
	}

	[Fact]
	public async Task SocketHelloPongAndAuthorizedBroadcast() {
		await using var host = new TestHost();
		using HttpClient owner = await host.LoginAsync("owner");
		HttpResponseMessage login = await owner.PostAsJsonAsync("/api/auth/login", new { Username = "owner", Password = "test password" }, Database.Json);
		string cookie = Assert.Single(login.Headers.GetValues("Set-Cookie")).Split(';')[0];
		var client = host.Server.CreateWebSocketClient();
		client.ConfigureRequest = request => request.Headers["Cookie"] = cookie;
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		using WebSocket socket = await client.ConnectAsync(new Uri("ws://localhost/api/ws"), timeout.Token);
		async Task<JsonObject> Receive() {
			byte[] buffer = new byte[8192];
			WebSocketReceiveResult frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), timeout.Token);
			Assert.True(frame.EndOfMessage);
			return JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, frame.Count))!.AsObject();
		}
		Assert.Equal("hello", (await Receive()).Required("event"));
		await socket.SendAsync("{\"type\":\"ping\"}"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
		Assert.Equal("pong", (await Receive()).Required("event"));
		(await owner.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = "broadcast" }, Database.Json)).EnsureSuccessStatusCode();
		JsonObject message = await Receive();
		Assert.Equal("message.created", message.Required("event"));
		Assert.Equal("broadcast", (string?)message["data"]?["message"]?["content_text"]);
		await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
	}
}
