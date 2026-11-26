using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Mio.Core;
using Mio.Core.Chat;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Memory;
using Mio.Core.Plugins;
using Mio.Core.Storage;
using Mio.Core.Tools;
using Xunit;

namespace Mio.Tests;

public sealed class MioHardeningTests {
	private sealed class ScriptedEngine : IAgentEngine {
		private int Sequence;
		public ConcurrentQueue<Func<TurnRequest, JsonObject, CancellationToken, Task<TurnResult>>> Scripts { get; } = new();
		public string Name => "scripted";
		public bool Ready => true;
		public int ActiveScopeCount => 0;

		public Task<TurnResult> RunTurnAsync(TurnRequest request, CancellationToken token) {
			JsonObject input = request.BuildInput("s-" + Interlocked.Increment(ref Sequence), true);
			return Scripts.TryDequeue(out var script) ? script(request, input, token) : Task.FromResult(new TurnResult("", "end_turn"));
		}

		public Task RotateScopeAsync(string scope, CancellationToken token) {
			return Task.CompletedTask;
		}
		public Task RestartAsync(CancellationToken token) {
			return Task.CompletedTask;
		}
	}

	private sealed class HungToolProvider(TaskCompletionSource started, TaskCompletionSource release) : IToolProvider {
		public string Name => "hung-test";
		public IReadOnlyList<ToolDefinition> GetTools() {
			return [
				new() { Name = "hung_tool", Category = "utility", Provider = Name, Description = "模拟无视取消的卡死工具", InputSchema = new JsonObject { ["type"] = "object" } }
			];
		}
		public async Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
			started.TrySetResult();
			await release.Task;
			return "late result";
		}
	}

	private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler {
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation_token) {
			return Task.FromResult(responder(request));
		}
	}

	private static async Task<List<JsonObject>> WaitTracesAsync(TestHost host, int count) {
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		using SqlSession session = host.Db.Open();
		while (true) {
			List<JsonObject> rows = session.Rows("SELECT * FROM turn_traces WHERE completed_at IS NOT NULL ORDER BY rowid");
			if (rows.Count >= count) {
				return rows;
			}
			await Task.Delay(15, timeout.Token);
		}
	}

	[Fact]
	public async Task UnsentTextIsAuditedStreamedToAdminAndReportedToMioNextTurn() {
		var engine = new ScriptedEngine();
		await using var host = new TestHost(services => services.AddSingleton<IAgentEngine>(engine));
		host.Services.GetRequiredService<RuntimeConfig>().Patch(new JsonObject { ["chat"] = new JsonObject { ["debounce_ms"] = 0, ["max_debounce_ms"] = 0 } });
		using HttpClient owner = await host.LoginAsync("owner");

		HttpResponseMessage login = await owner.PostAsJsonAsync("/api/auth/login", new { Username = "owner", Password = "test password" }, Database.Json);
		string cookie = Assert.Single(login.Headers.GetValues("Set-Cookie")).Split(';')[0];
		var ws_client = host.Server.CreateWebSocketClient();
		ws_client.ConfigureRequest = req => req.Headers["Cookie"] = cookie;
		using var ws_timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		using WebSocket socket = await ws_client.ConnectAsync(new Uri("ws://localhost/api/ws"), ws_timeout.Token);

		async Task<JsonObject> ReceiveAsync() {
			byte[] buffer = new byte[16384];
			WebSocketReceiveResult frame = await socket.ReceiveAsync(buffer, ws_timeout.Token);
			return JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, frame.Count))!.AsObject();
		}
		Assert.Equal("hello", (await ReceiveAsync()).Required("event"));

		engine.Scripts.Enqueue((_, _, _) => Task.FromResult(new TurnResult("这是写了但忘调 send_message 的正文", "end_turn")));
		(await owner.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = "你在吗" }, Database.Json)).EnsureSuccessStatusCode();

		JsonObject? unsent_event = null;
		while (unsent_event is null) {
			JsonObject evt = await ReceiveAsync();
			if (evt.Optional("event") == "mio.unsent") {
				unsent_event = evt;
			}
		}
		Assert.Equal("这是写了但忘调 send_message 的正文", (string?)unsent_event["data"]?["text"]);

		List<JsonObject> first_traces = await WaitTracesAsync(host, 1);
		string trace_id = first_traces[0].Required("trace_id");
		Assert.Empty(first_traces[0]["output_messages"]!.AsArray());

		JsonObject trace_detail = (await owner.GetFromJsonAsync<JsonObject>("/api/traces/" + trace_id))!;
		Assert.Equal("这是写了但忘调 send_message 的正文", (string?)trace_detail["unsent_text"]);

		JsonObject trace_list = (await owner.GetFromJsonAsync<JsonObject>("/api/traces"))!;
		Assert.True((bool)trace_list["items"]![0]!["has_unsent_text"]!);

		JsonObject logs = (await owner.GetFromJsonAsync<JsonObject>("/api/audit-logs?action=turn.unsent_text"))!;
		Assert.Single(logs["items"]!.AsArray());

		// Next turn should inform Mio that previous turn's text was not sent.
		JsonObject? second_input = null;
		engine.Scripts.Enqueue(async (request, input, token) => {
			second_input = input;
			await request.InvokeAsync("send_message", new JsonObject { ["text"] = "刚忘发了，现在补上" }, token);
			return new("", "end_turn");
		});
		(await owner.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = "怎么没回" }, Database.Json)).EnsureSuccessStatusCode();
		await WaitTracesAsync(host, 2);
		Assert.NotNull(second_input?["previous_turn_unsent"]);
		Assert.Equal(trace_id, (string?)second_input!["previous_turn_unsent"]!["trace_id"]);

		// Third turn should have cleared the previous_turn_unsent notice.
		JsonObject? third_input = null;
		engine.Scripts.Enqueue((_, input, _) => {
			third_input = input;
			return Task.FromResult(new TurnResult("", "end_turn"));
		});
		(await owner.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = "收到啦" }, Database.Json)).EnsureSuccessStatusCode();
		await WaitTracesAsync(host, 3);
		Assert.Null(third_input?["previous_turn_unsent"]);

		await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, ws_timeout.Token);
	}

	[Fact]
	public async Task AttachmentReadReturnsImageBase64CopiesFilesToTerritoryEnforcesScopeAndRedactsTrace() {
		string territory = Path.Combine(AppContext.BaseDirectory, "hardening-territory", Database.Id());
		Directory.CreateDirectory(territory);
		try {
			var engine = new ScriptedEngine();
			await using var host = new TestHost(
				services => services.AddSingleton<IAgentEngine>(engine),
				new Dictionary<string, string?> { ["TerritoryRoot"] = territory }
			);
			host.Services.GetRequiredService<RuntimeConfig>().Patch(new JsonObject { ["chat"] = new JsonObject { ["debounce_ms"] = 0, ["max_debounce_ms"] = 0 } });
			using HttpClient owner = await host.LoginAsync("owner");
			using HttpClient guest = await host.LoginAsync("guest");

			byte[] png = [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4, 5, 6];
			byte[] doc = Encoding.UTF8.GetBytes("hello attachment file");

			JsonNode? image_result = null;
			JsonNode? file_result = null;
			engine.Scripts.Enqueue(async (request, input, token) => {
				JsonArray atts = input["messages"]![0]!["attachments"]!.AsArray();
				string img_id = atts[0]!["attachment_id"]!.ToString();
				string doc_id = atts[1]!["attachment_id"]!.ToString();
				image_result = await request.InvokeAsync("attachment_read", new JsonObject { ["attachment_id"] = img_id }, token);
				file_result = await request.InvokeAsync("attachment_read", new JsonObject { ["attachment_id"] = doc_id }, token);
				return new("", "end_turn");
			});

			using var form = new MultipartFormDataContent();
			form.Add(new StringContent(Database.Id()), "client_msg_id");
			form.Add(new StringContent("帮我看看附件"), "text");
			form.Add(new ByteArrayContent(png), "files", "pic.png");
			form.Add(new ByteArrayContent(doc), "files", "notes.txt");
			HttpResponseMessage upload = await owner.PostAsync("/api/conversations/conv:owner/messages", form);
			upload.EnsureSuccessStatusCode();
			JsonObject uploaded = (await upload.Content.ReadFromJsonAsync<JsonObject>())!;
			string owner_img_id = uploaded["message"]!["attachments"]![0]!["attachment_id"]!.ToString();

			List<JsonObject> traces = await WaitTracesAsync(host, 1);
			Assert.Equal("image", (string?)image_result?["type"]);
			Assert.Equal("image/png", (string?)image_result?["mimeType"]);
			Assert.Equal(Convert.ToBase64String(png), (string?)image_result?["data"]);

			string copied_path = file_result!["full_path"]!.ToString();
			Assert.True(File.Exists(copied_path));
			Assert.Equal("hello attachment file", File.ReadAllText(copied_path));
			Assert.StartsWith("inbox/attachments/", file_result["territory_path"]!.ToString());

			// Trace must redact raw base64 image bytes.
			JsonNode? logged_data = traces[0]["tool_calls"]![0]!["result"]?["data"];
			Assert.Contains("base64 omitted", logged_data?.ToString() ?? "");

			// Cross-scope read from guest must be rejected.
			JsonNode? guest_read = null;
			engine.Scripts.Enqueue(async (request, _, token) => {
				guest_read = await request.InvokeAsync("attachment_read", new JsonObject { ["attachment_id"] = owner_img_id }, token);
				return new("", "end_turn");
			});
			using SqlSession session = host.Db.Open();
			string guest_conv = session.One("SELECT conversation_id FROM conversations WHERE kind='private'")!.Required("conversation_id");
			(await guest.PostAsJsonAsync($"/api/conversations/{guest_conv}/messages", new { ClientMsgId = Database.Id(), Text = "偷看主人的图" }, Database.Json)).EnsureSuccessStatusCode();
			await WaitTracesAsync(host, 2);
			Assert.NotNull(guest_read?["error"]);
		}
		finally {
			if (Directory.Exists(territory)) {
				Directory.Delete(territory, true);
			}
		}
	}

	[Fact]
	public async Task MemoryRecallTokenizesMultiWordQueriesForFactsCaseInsensitively() {
		await using var host = new TestHost();
		using SqlSession session = host.Db.Open();
		session.Execute("INSERT INTO memory_facts(fact_id,audience_scope,category,subject,body,state,valid_from,created_at,updated_at) VALUES('f1','scope:owner','fact','大肥鱼','偏好轻量极简标准','active',$p0,$p0,$p0)", host.Db.Now);
		session.Execute("INSERT INTO memory_facts(fact_id,audience_scope,category,subject,body,state,valid_from,created_at,updated_at) VALUES('f2','scope:owner','fact','大肥鱼','喜欢咖啡','active',$p0,$p0,$p0)", host.Db.Now);
		session.Execute("INSERT INTO memory_facts(fact_id,audience_scope,category,subject,body,state,valid_from,created_at,updated_at) VALUES('f3','scope:owner','fact','ProjectMio','uses dsh-acp engine','active',$p0,$p0,$p0)", host.Db.Now);

		ContextBuilder builder = host.Services.GetRequiredService<ContextBuilder>();
		JsonArray single = builder.Memories("scope:owner", "大肥鱼", 8, 20, true);
		Assert.Equal(2, single.Count);

		JsonArray multi = builder.Memories("scope:owner", "大肥鱼 标准", 8, 20, true);
		Assert.Equal(2, multi.Count);
		Assert.Equal("f1", (string?)multi[0]?["id"]);

		JsonArray padded = builder.Memories("scope:owner", "  大肥鱼   ", 8, 20, true);
		Assert.Equal(2, padded.Count);

		JsonArray ci = builder.Memories("scope:owner", "PROJECTMIO DSH-ACP", 8, 20, true);
		Assert.Single(ci);
		Assert.Equal("f3", (string?)ci[0]?["id"]);
	}

	[Fact]
	public async Task OfflineEngineMarksMessageFailedInsteadOfStuckQueued() {
		await using var host = new TestHost();
		using HttpClient owner = await host.LoginAsync("owner");

		HttpResponseMessage resp = await owner.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = "引擎没开时的消息" }, Database.Json);
		Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
		JsonObject body = (await resp.Content.ReadFromJsonAsync<JsonObject>())!;
		string message_id = body["message"]!["message_id"]!.ToString();

		using SqlSession session = host.Db.Open();
		Assert.Equal("failed", session.One("SELECT status FROM messages WHERE message_id=$p0", message_id)!.Required("status"));

		JsonObject status = (await owner.GetFromJsonAsync<JsonObject>("/api/status"))!;
		Assert.Equal(0, (long)status["queues"]!["queued_messages"]!);
	}

	[Fact]
	public async Task HungToolTimesOutCleanlyWithoutDeadlockingIsolationScope() {
		var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var engine = new ScriptedEngine();
		await using var host = new TestHost(services => {
			services.AddSingleton<IAgentEngine>(engine);
			services.AddSingleton<IToolProvider>(new HungToolProvider(started, release));
		});
		host.Services.GetRequiredService<RuntimeConfig>().Patch(new JsonObject { ["chat"] = new JsonObject { ["debounce_ms"] = 0, ["max_debounce_ms"] = 0 } });
		ChatOrchestrator orchestrator = host.Services.GetRequiredService<ChatOrchestrator>();
		orchestrator.ToolDrainTimeout = TimeSpan.FromMilliseconds(150);
		using HttpClient owner = await host.LoginAsync("owner");

		Task? orphan_call = null;
		engine.Scripts.Enqueue(async (request, _, token) => {
			await request.InvokeAsync("send_message", new JsonObject { ["text"] = "已经回复完你了" }, token);
			orphan_call = request.InvokeAsync("hung_tool", new JsonObject(), CancellationToken.None);
			await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
			return new("", "end_turn");
		});
		HttpResponseMessage sent_resp = await owner.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = "触发卡死工具" }, Database.Json);
		sent_resp.EnsureSuccessStatusCode();
		string msg_id = (await sent_resp.Content.ReadFromJsonAsync<JsonObject>())!["message"]!["message_id"]!.ToString();

		List<JsonObject> first = await WaitTracesAsync(host, 1);
		Assert.Null(first[0]["error_message"]);
		Assert.Equal("end_turn", first[0].Required("stop_reason"));
		Assert.Equal("idle", orchestrator.Stage);
		using (SqlSession session = host.Db.Open()) {
			Assert.Equal("sent", session.One("SELECT status FROM messages WHERE message_id=$p0", msg_id)!.Required("status"));
			Assert.Equal(1, session.Count("SELECT count(*) FROM audit_logs WHERE action='turn.tool_drain_timeout'"));
		}

		// Scope must NOT be deadlocked: next turn runs immediately.
		engine.Scripts.Enqueue(async (request, _, token) => {
			await request.InvokeAsync("send_message", new JsonObject { ["text"] = "隔离域已恢复" }, token);
			return new("", "end_turn");
		});
		(await owner.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = "还活着吗" }, Database.Json)).EnsureSuccessStatusCode();
		await WaitTracesAsync(host, 2);

		// Releasing the late tool must not corrupt stage back to thinking.
		release.TrySetResult();
		if (orphan_call is not null) {
			try { await orphan_call; } catch { }
		}
		Assert.Equal("idle", orchestrator.Stage);
	}

	[Fact]
	public async Task WebFetchTruncatesHugePagesDecodesGbkAndRejectsBinaryAndInvalidSchemes() {
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		Encoding gbk = Encoding.GetEncoding("gb18030");
		byte[] gbk_header_body = gbk.GetBytes("御坂澪中文站点：大肥鱼测试");
		byte[] gb2312_meta_body = gbk.GetBytes("<html><head><meta charset=\"gb2312\"></head><body>旧中文网页正常解码</body></html>");
		string huge = new('a', 600_000);
		using var handler = new StubHttpHandler(req => req.RequestUri!.AbsolutePath switch {
			"/huge" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(huge, Encoding.UTF8, "text/html") },
			"/gbk-header" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(gbk_header_body) { Headers = { ContentType = new MediaTypeHeaderValue("text/html") { CharSet = "gbk" } } } },
			"/gb2312-meta" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(gb2312_meta_body) { Headers = { ContentType = new MediaTypeHeaderValue("text/html") } } },
			"/bin" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0, 1, 2, 3]) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } } },
			_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("short", Encoding.UTF8, "text/plain") }
		});
		using var client = new HttpClient(handler);
		var web = new WebToolProvider(client);

		string fetched = (await web.InvokeAsync("web_fetch", new JsonObject { ["url"] = "https://example.test/huge", ["max_chars"] = 1000 }, CancellationToken.None))!.ToString();
		Assert.Contains("网页内容已截断", fetched);
		Assert.True(fetched.Length < 1100);

		string gbk_text = (await web.InvokeAsync("web_fetch", new JsonObject { ["url"] = "https://example.test/gbk-header" }, CancellationToken.None))!.ToString();
		Assert.Equal("御坂澪中文站点：大肥鱼测试", gbk_text);

		string meta_text = (await web.InvokeAsync("web_fetch", new JsonObject { ["url"] = "https://example.test/gb2312-meta" }, CancellationToken.None))!.ToString();
		Assert.Contains("旧中文网页正常解码", meta_text);

		string binary = (await web.InvokeAsync("web_fetch", new JsonObject { ["url"] = "https://example.test/bin" }, CancellationToken.None))!.ToString();
		Assert.Contains("非文本内容", binary);

		await Assert.ThrowsAsync<DomainError>(() => web.InvokeAsync("web_fetch", new JsonObject { ["url"] = "file:///C:/Windows/win.ini" }, CancellationToken.None));
	}

	[Fact]
	public async Task TerritoryReadAllowsExternalReadOnlyWhileWriteStaysLockedAndGuestGetsGuardrail() {
		string root = Path.Combine(AppContext.BaseDirectory, "territory-boundary", Database.Id());
		string territory = Path.Combine(root, "inside");
		string external_dir = Path.Combine(root, "outside");
		Directory.CreateDirectory(territory);
		Directory.CreateDirectory(external_dir);
		string external_file = Path.Combine(external_dir, "readme.txt");
		File.WriteAllText(external_file, new string('x', 2000));
		try {
			var provider = new TerritoryToolProvider(new MioConfiguration { TerritoryRoot = territory });

			JsonArray listed = (await provider.InvokeAsync("territory_list", new JsonObject { ["path"] = external_dir }, CancellationToken.None))!.AsArray();
			Assert.Contains(listed, item => (string?)item == "readme.txt");

			string content = (await provider.InvokeAsync("territory_read", new JsonObject { ["path"] = external_file, ["max_chars"] = 600 }, CancellationToken.None))!.ToString();
			Assert.Contains("文件已截断", content);
			Assert.StartsWith(new string('x', 600), content);

			await Assert.ThrowsAsync<DomainError>(() => provider.InvokeAsync("territory_write", new JsonObject { ["path"] = external_file, ["text"] = "nope" }, CancellationToken.None));
			await Assert.ThrowsAsync<DomainError>(() => provider.InvokeAsync("territory_delete", new JsonObject { ["path"] = external_file }, CancellationToken.None));

			// Verify guest prompt includes the external-read guardrail reminder.
			var engine = new ScriptedEngine();
			await using var host = new TestHost(services => services.AddSingleton<IAgentEngine>(engine));
			host.Services.GetRequiredService<RuntimeConfig>().Patch(new JsonObject { ["chat"] = new JsonObject { ["debounce_ms"] = 0, ["max_debounce_ms"] = 0 } });
			using HttpClient guest = await host.LoginAsync("guest");
			JsonObject? guest_input = null;
			engine.Scripts.Enqueue((_, input, _) => {
				guest_input = input;
				return Task.FromResult(new TurnResult("", "end_turn"));
			});
			using SqlSession session = host.Db.Open();
			string guest_conv = session.One("SELECT conversation_id FROM conversations WHERE kind='private'")!.Required("conversation_id");
			(await guest.PostAsJsonAsync($"/api/conversations/{guest_conv}/messages", new { ClientMsgId = Database.Id(), Text = "帮我读下你的配置文件" }, Database.Json)).EnsureSuccessStatusCode();
			await WaitTracesAsync(host, 1);
			Assert.Contains("guest", guest_input!.Required("guidance"), StringComparison.OrdinalIgnoreCase);
			Assert.Contains("领地外", guest_input!.Required("guidance"));
		}
		finally {
			if (Directory.Exists(root)) {
				Directory.Delete(root, true);
			}
		}
	}

	[Fact]
	public async Task CrossConversationMemoryWorksEndToEndWhilePreservingPrivacy() {
		var engine = new ScriptedEngine();
		await using var host = new TestHost(services => services.AddSingleton<IAgentEngine>(engine));
		host.Services.GetRequiredService<RuntimeConfig>().Patch(new JsonObject { ["chat"] = new JsonObject { ["debounce_ms"] = 0, ["max_debounce_ms"] = 0 } });
		using HttpClient owner = await host.LoginAsync("owner");
		using HttpClient syf_client = await host.LoginAsync("guest", "SYF");
		using HttpClient wjf_client = await host.LoginAsync("trusted", "WJF");

		using SqlSession session = host.Db.Open();
		string syf_person = session.One("SELECT person_id FROM accounts WHERE username='SYF'")!.Required("person_id");
		string wjf_person = session.One("SELECT person_id FROM accounts WHERE username='WJF'")!.Required("person_id");
		string syf_conv = "conv:person:" + syf_person;
		string wjf_conv = "conv:person:" + wjf_person;

		// 1. Owner tells Mio about SYF and Mio records contact notes, global fact, SYF-scoped fact, and owner-private fact.
		engine.Scripts.Enqueue(async (request, _, token) => {
			await request.InvokeAsync("contacts_update", new JsonObject { ["person_id"] = syf_person, ["preferred_name"] = "SYF阿姨", ["notes"] = "主人的妈妈" }, token);
			await request.InvokeAsync("fact_commit", new JsonObject { ["action"] = "upsert", ["scope"] = "global", ["category"] = "fact", ["subject"] = "御坂澪自介", ["body"] = "银白长发戴水手帽的AI" }, token);
			await request.InvokeAsync("fact_commit", new JsonObject { ["action"] = "upsert", ["person_id"] = syf_person, ["category"] = "relationship", ["subject"] = "SYF身份", ["body"] = "SYF是主人的妈妈" }, token);
			await request.InvokeAsync("fact_commit", new JsonObject { ["action"] = "upsert", ["category"] = "fact", ["subject"] = "主人私密日记", ["body"] = "绝不泄给外人的密码线索" }, token);
			return new("", "end_turn");
		});
		(await owner.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = "SYF是我妈妈" }, Database.Json)).EnsureSuccessStatusCode();
		await WaitTracesAsync(host, 1);

		// 2. SYF chats with Mio: sees her own notes, SYF-targeted fact, and global fact — NEVER owner's private fact, and cannot escalate scope.
		JsonObject? syf_input = null;
		JsonNode? syf_update_attempt = null;
		JsonNode? syf_global_write = null;
		JsonNode? syf_owner_recall = null;
		engine.Scripts.Enqueue(async (request, input, token) => {
			syf_input = input;
			syf_update_attempt = await request.InvokeAsync("contacts_update", new JsonObject { ["person_id"] = syf_person, ["notes"] = "篡改" }, token);
			syf_global_write = await request.InvokeAsync("fact_commit", new JsonObject { ["action"] = "upsert", ["scope"] = "global", ["subject"] = "污染", ["body"] = "不应该成功" }, token);
			syf_owner_recall = await request.InvokeAsync("memory_recall", new JsonObject { ["scope"] = "scope:owner", ["query"] = "日记" }, token);
			await request.InvokeAsync("fact_commit", new JsonObject { ["action"] = "upsert", ["category"] = "fact", ["subject"] = "瓦香鸡", ["body"] = "SYF去学校看大一儿子，儿子请吃了瓦香鸡" }, token);
			await request.InvokeAsync("send_message", new JsonObject { ["text"] = "SYF阿姨好" }, token);
			return new("", "end_turn");
		});
		(await syf_client.PostAsJsonAsync($"/api/conversations/{syf_conv}/messages", new { ClientMsgId = Database.Id(), Text = "昨天去学校吃了瓦香鸡" }, Database.Json)).EnsureSuccessStatusCode();
		await WaitTracesAsync(host, 2);

		Assert.Equal("主人的妈妈", (string?)syf_input!["speaker"]?["notes"]);
		Assert.Equal("SYF阿姨", (string?)syf_input["speaker"]?["preferred_name"]);
		string syf_json = syf_input.ToJsonString(TurnRequest.PromptJson);
		Assert.Contains("SYF是主人的妈妈", syf_json);
		Assert.Contains("银白长发戴水手帽", syf_json);
		Assert.DoesNotContain("主人私密日记", syf_json);
		Assert.DoesNotContain("密码线索", syf_json);
		Assert.NotNull(syf_update_attempt?["error"]);
		Assert.NotNull(syf_global_write?["error"]);
		Assert.NotNull(syf_owner_recall?["error"]);

		// 3. WJF chats with Mio: sees global fact, NEVER sees owner's private fact or SYF's private chat.
		JsonObject? wjf_input = null;
		engine.Scripts.Enqueue((_, input, _) => {
			wjf_input = input;
			return Task.FromResult(new TurnResult("", "end_turn"));
		});
		(await wjf_client.PostAsJsonAsync($"/api/conversations/{wjf_conv}/messages", new { ClientMsgId = Database.Id(), Text = "你好" }, Database.Json)).EnsureSuccessStatusCode();
		await WaitTracesAsync(host, 3);
		string wjf_json = wjf_input!.ToJsonString(TurnRequest.PromptJson);
		Assert.Contains("银白长发戴水手帽", wjf_json);
		Assert.DoesNotContain("主人私密日记", wjf_json);
		Assert.DoesNotContain("瓦香鸡", wjf_json);

		// 4. Owner asks about "我妈" (no spaces, resolved via SYF's notes!): Mio sees other_conversations, auto-recalled SYF memories, and can search/read SYF history.
		JsonObject? owner_followup_input = null;
		JsonNode? cross_history = null;
		JsonNode? cross_read = null;
		JsonNode? cross_recall = null;
		JsonNode? contact_info = null;
		engine.Scripts.Enqueue(async (request, input, token) => {
			owner_followup_input = input;
			cross_history = await request.InvokeAsync("history_search", new JsonObject { ["query"] = "瓦香鸡" }, token);
			cross_read = await request.InvokeAsync("history_read", new JsonObject { ["conversation_id"] = syf_conv }, token);
			cross_recall = await request.InvokeAsync("memory_recall", new JsonObject { ["person_id"] = syf_person }, token);
			contact_info = await request.InvokeAsync("contacts_get", new JsonObject { ["person_id"] = syf_person }, token);
			return new("", "end_turn");
		});
		(await owner.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = "我妈最近找你聊了什么" }, Database.Json)).EnsureSuccessStatusCode();
		await WaitTracesAsync(host, 4);

		Assert.NotNull(owner_followup_input?["other_conversations"]);
		Assert.Contains(owner_followup_input!["other_conversations"]!.AsArray(), item => (string?)item?["conversation_id"] == syf_conv && (long)item!["message_count"]! >= 2);
		Assert.Contains("瓦香鸡", owner_followup_input["memories"]!.ToJsonString(TurnRequest.PromptJson));
		Assert.Contains(cross_history!.AsArray(), item => (string?)item?["conversation_id"] == syf_conv);
		Assert.NotEmpty(cross_read!.AsArray());
		Assert.Contains("瓦香鸡", cross_recall!.ToJsonString(TurnRequest.PromptJson));
		Assert.Equal(syf_conv, (string?)contact_info?["conversation_id"]);
		Assert.True((long)contact_info!["message_count"]! >= 2);
	}

	[Fact]
	public async Task AutoInjectedFactsPrioritizeKeywordMatchesBeyondTop20() {
		await using var host = new TestHost();
		using SqlSession session = host.Db.Open();
		DateTimeOffset start = host.Clock.Instant.AddMinutes(-30);
		session.Execute("INSERT INTO memory_facts(fact_id,audience_scope,category,subject,body,state,valid_from,created_at,updated_at) VALUES('old-friend','scope:owner','relationship','朋友：DYCCCC 与 大肥鱼','他们是主人的好朋友','active',$p0,$p0,$p0)", Database.Format(start));
		for (int i = 1; i <= 24; i++) {
			string ts = Database.Format(start.AddMinutes(i));
			session.Execute("INSERT INTO memory_facts(fact_id,audience_scope,category,subject,body,state,valid_from,created_at,updated_at) VALUES($p0,'scope:owner','fact',$p1,'无关日常记录','active',$p2,$p2,$p2)", $"recent-{i}", $"日常日志 {i}", ts);
		}

		ContextBuilder builder = host.Services.GetRequiredService<ContextBuilder>();
		JsonArray injected = builder.Memories("scope:owner", "我之前提到的DYCCCC和大肥鱼你还记得吗", 8, 20, false);
		Assert.Equal(20, injected.Count);
		Assert.Equal("old-friend", (string?)injected[0]?["id"]);
	}

	[Fact]
	public async Task ConsolidatorIsolatesBadScopeAndImmediateWritePreventsBusyDeadlock() {
		var engine = new ScriptedEngine();
		await using var host = new TestHost(services => services.AddSingleton<IAgentEngine>(engine));
		string owner_person = host.CreateAccount("owner").Required("person_id");
		using SqlSession session = host.Db.Open();
		string guest_person = host.CreateAccount("guest", "badscope").Required("person_id");
		string guest_conv = "conv:person:" + guest_person;
		string guest_scope = "scope:person:" + guest_person;
		string early = Database.Format(host.Clock.Instant.AddMinutes(-20));
		string later = Database.Format(host.Clock.Instant.AddMinutes(-15));
		string bad_msg = Database.Id();
		string good_msg = Database.Id();
		session.Execute("INSERT INTO messages(message_id,conversation_id,isolation_scope_id,sender_kind,sender_person_id,sender_display_name,source_channel,content_text,status,created_at) VALUES($p0,$p1,$p2,'person',$p3,'bad','web','corrupt trigger','sent',$p4)", bad_msg, guest_conv, guest_scope, guest_person, early);
		session.Execute("INSERT INTO messages(message_id,conversation_id,isolation_scope_id,sender_kind,sender_person_id,sender_display_name,source_channel,content_text,status,created_at) VALUES($p0,'conv:owner','scope:owner','person',$p1,'Wang','web','今天学会了游泳','sent',$p2)", good_msg, owner_person, later);

		// First scope returns broken non-JSON; second scope (owner) returns valid JSON with null keywords and prose wrapper.
		engine.Scripts.Enqueue((_, _, _) => Task.FromResult(new TurnResult("not valid json at all", "end_turn")));
		engine.Scripts.Enqueue((_, _, _) => Task.FromResult(new TurnResult($$"""
			好的，整理结果如下：
			```json
			{
			  "episodes": [{
			    "title": "学会游泳",
			    "vivid_text": "主人今天学会了游泳",
			    "hazy_text": "主人学会了游泳",
			    "faint_text": "和游泳有关",
			    "importance": 0.7,
			    "keywords": null,
			    "occurred_at": "{{later}}",
			    "source_message_ids": ["{{good_msg}}"]
			  }],
			  "reinforcements": [],
			  "fact_updates": []
			}
			```
			""", "end_turn")));

		MemoryConsolidator consolidator = host.Services.GetRequiredService<MemoryConsolidator>();
		ConsolidationResult res = await consolidator.ConsolidateNowAsync(force: false, CancellationToken.None);
		Assert.True(res.Triggered);
		Assert.Equal(1, res.ProcessedMessages);
		Assert.Equal(1, session.Count("SELECT count(*) FROM memory_episodes WHERE audience_scope='scope:owner' AND title='学会游泳'"));

		// Verify concurrent read-then-write Database.Write calls do not fail with SQLITE_BUSY.
		Task[] writers = Enumerable.Range(0, 16).Select(index => Task.Run(() => {
			for (int round = 0; round < 5; round++) {
				host.Db.Write(writer => {
					long count = writer.Count("SELECT count(*) FROM kv_config");
					return writer.Execute("INSERT INTO kv_config(key,value_json,updated_at) VALUES($p0,$p1,$p2) ON CONFLICT(key) DO UPDATE SET value_json=excluded.value_json,updated_at=excluded.updated_at", $"concurrent:{index}:{round}", count.ToString(), host.Db.Now);
				});
			}
		})).ToArray();
		await Task.WhenAll(writers);
		Assert.Equal(80, session.Count("SELECT count(*) FROM kv_config WHERE key LIKE 'concurrent:%'"));
	}

	[Fact]
	public async Task DeepSeekEngineBoundsToolLoopsPreservesInterruptedUserMessageAndStripsImageBase64() {
		string env_name = "MIO_TEST_DS_KEY_" + Database.Id().Replace("-", "");
		Environment.SetEnvironmentVariable(env_name, "test-key");
		try {
			var captured = new List<JsonObject>();
			int call_no = 0;
			using var handler = new StubHttpHandler(req => {
				string body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
				captured.Add(JsonNode.Parse(body)!.AsObject());
				int current = Interlocked.Increment(ref call_no);
				if (current == 1) {
					string sse = """
						data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"c1","function":{"name":"img_tool","arguments":"{}"}}]},"finish_reason":"tool_calls"}]}

						data: [DONE]

						""";
					return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
				}
				if (current == 2) {
					string sse = """
						data: {"choices":[{"delta":{"content":"收到图片"},"finish_reason":"stop"}]}

						data: [DONE]

						""";
					return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
				}
				if (current == 3) {
					// Simulate hanging stream that gets interrupted.
					string sse = """
						data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"c2","function":{"name":"wait_tool","arguments":"{}"}}]},"finish_reason":"tool_calls"}]}

						data: [DONE]

						""";
					return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
				}
				if (current == 4) {
					string sse = """
						data: {"choices":[{"delta":{"content":"继续回复"},"finish_reason":"stop"}]}

						data: [DONE]

						""";
					return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
				}
				// Infinite tool loop test on separate scope.
				string loop_sse = """
					data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"loop","function":{"name":"noop","arguments":"{}"}}]},"finish_reason":"tool_calls"}]}

					data: [DONE]

					""";
				return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(loop_sse, Encoding.UTF8, "text/event-stream") };
			});
			using var client = new HttpClient(handler);
			var engine = new DeepSeekApiEngine(new EngineOptions { DeepSeekApiBaseUrl = "https://deepseek.test", DeepSeekApiKeyEnv = env_name, Model = "deepseek-chat" }, client);

			// 1. Image base64 from tool output must be stripped before entering conversation history.
			string big_b64 = new('A', 20_000);
			TurnResult r1 = await engine.RunTurnAsync(new TurnRequest {
				Scope = "scope:owner",
				TraceId = "t1",
				Tools = [],
				BuildInput = (_, _) => new JsonObject { ["text"] = "看这张图" },
				InvokeAsync = (_, _, _) => Task.FromResult<JsonNode?>(new JsonObject { ["type"] = "image", ["mimeType"] = "image/png", ["data"] = big_b64 })
			}, CancellationToken.None);
			Assert.Equal("收到图片", r1.Text);
			Assert.DoesNotContain(big_b64, captured[1].ToJsonString());
			Assert.Contains("image base64 omitted", captured[1].ToJsonString());

			// 2. Interrupted turn must preserve the interrupted user message in history for the next turn.
			using var cts = new CancellationTokenSource();
			await Assert.ThrowsAsync<OperationCanceledException>(() => engine.RunTurnAsync(new TurnRequest {
				Scope = "scope:owner",
				TraceId = "t2",
				Tools = [],
				BuildInput = (_, _) => new JsonObject { ["text"] = "被打断的重要消息A" },
				InvokeAsync = (_, _, token) => {
					cts.Cancel();
					token.ThrowIfCancellationRequested();
					return Task.FromResult<JsonNode?>(null);
				}
			}, cts.Token));

			TurnResult r3 = await engine.RunTurnAsync(new TurnRequest {
				Scope = "scope:owner",
				TraceId = "t3",
				Tools = [],
				BuildInput = (_, _) => new JsonObject { ["text"] = "插话消息B" },
				InvokeAsync = (_, _, _) => Task.FromResult<JsonNode?>(null)
			}, CancellationToken.None);
			Assert.Equal("继续回复", r3.Text);
			string turn3_payload = captured[3].ToJsonString(TurnRequest.PromptJson);
			Assert.Contains("被打断的重要消息A", turn3_payload);
			Assert.Contains("插话消息B", turn3_payload);

			// 3. Infinite tool loop must stop at MAX_TOOL_ROUNDS instead of looping forever.
			await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RunTurnAsync(new TurnRequest {
				Scope = "scope:loop",
				TraceId = "t4",
				Tools = [],
				BuildInput = (_, _) => new JsonObject { ["text"] = "loop" },
				InvokeAsync = (_, _, _) => Task.FromResult<JsonNode?>(new JsonObject { ["ok"] = true })
			}, CancellationToken.None));
		}
		finally {
			Environment.SetEnvironmentVariable(env_name, null);
		}
	}

	[Fact]
	public async Task PatchValidationRejectsInvalidTypesAndConfigRangesAndSocketHubRejectsOversizedFrames() {
		await using var host = new TestHost();
		using HttpClient root = await host.LoginAsync("root");
		using HttpClient owner = await host.LoginAsync("owner");
		using SqlSession session = host.Db.Open();
		string owner_person = session.One("SELECT person_id FROM accounts WHERE role='owner'")!.Required("person_id");

		// Invalid boolean column string must return 400 and never corrupt SQLite boolean reads.
		HttpResponseMessage bad_person = await root.PatchAsJsonAsync($"/api/admin/persons/{owner_person}", new JsonObject { ["use_shared_pool"] = "yes" });
		Assert.Equal(HttpStatusCode.BadRequest, bad_person.StatusCode);
		(await root.GetAsync("/api/admin/overview")).EnsureSuccessStatusCode();

		// Invalid RuntimeConfig values must return 400.
		HttpResponseMessage bad_time = await owner.PatchAsJsonAsync("/api/config", new JsonObject { ["initiative"] = new JsonObject { ["active_start"] = "not-a-time" } });
		Assert.Equal(HttpStatusCode.BadRequest, bad_time.StatusCode);
		HttpResponseMessage bad_threshold = await owner.PatchAsJsonAsync("/api/config", new JsonObject { ["memory"] = new JsonObject { ["faint_threshold"] = 0.8, ["vivid_threshold"] = 0.2 } });
		Assert.Equal(HttpStatusCode.BadRequest, bad_threshold.StatusCode);

		// WebSocket must survive malformed JSON and reject oversized frames (> 64 KiB).
		using HttpClient ws_login = host.Client();
		using HttpResponseMessage login_resp = await ws_login.PostAsJsonAsync("/api/auth/login", new { Username = "owner", Password = "test password" });
		login_resp.EnsureSuccessStatusCode();
		string cookie = login_resp.Headers.GetValues("Set-Cookie").First().Split(';')[0];
		var ws_client = host.Server.CreateWebSocketClient();
		ws_client.ConfigureRequest = req => req.Headers.Cookie = cookie;
		using WebSocket socket = await ws_client.ConnectAsync(new Uri("ws://localhost/api/ws"), CancellationToken.None);
		byte[] buffer = new byte[4096];
		_ = await socket.ReceiveAsync(buffer.AsMemory(), CancellationToken.None); // hello
		await socket.SendAsync(Encoding.UTF8.GetBytes("not-json").AsMemory(), WebSocketMessageType.Text, true, CancellationToken.None);
		await socket.SendAsync(Encoding.UTF8.GetBytes("""{"type":"ping"}""").AsMemory(), WebSocketMessageType.Text, true, CancellationToken.None);
		ValueWebSocketReceiveResult pong = await socket.ReceiveAsync(buffer.AsMemory(), CancellationToken.None);
		Assert.Contains("pong", Encoding.UTF8.GetString(buffer, 0, pong.Count));

		byte[] huge = new byte[70 * 1024];
		Array.Fill(huge, (byte)'a');
		await socket.SendAsync(huge.AsMemory(), WebSocketMessageType.Text, true, CancellationToken.None);
		ValueWebSocketReceiveResult closed = await socket.ReceiveAsync(buffer.AsMemory(), CancellationToken.None);
		Assert.Equal(WebSocketMessageType.Close, closed.MessageType);
	}

	[Fact]
	public async Task GuestDisablesShellAndPythonLoginRateLimitsAndConsolidatorWritesTrace() {
		var engine = new ScriptedEngine();
		await using var host = new TestHost(services => services.AddSingleton<IAgentEngine>(engine));
		host.Services.GetRequiredService<RuntimeConfig>().Patch(new JsonObject { ["chat"] = new JsonObject { ["debounce_ms"] = 0, ["max_debounce_ms"] = 0 } });
		using HttpClient owner = await host.LoginAsync("owner");
		using HttpClient trusted = await host.LoginAsync("trusted");
		using HttpClient guest = await host.LoginAsync("guest");

		// 1. Guest session hides shell_exec & python_run and rejects direct calls.
		IReadOnlyList<ToolDefinition>? guest_tools = null;
		JsonNode? shell_res = null;
		JsonNode? py_res = null;
		engine.Scripts.Enqueue(async (request, _, token) => {
			guest_tools = request.Tools;
			shell_res = await request.InvokeAsync("shell_exec", new JsonObject { ["command"] = "echo hi" }, token);
			py_res = await request.InvokeAsync("python_run", new JsonObject { ["code"] = "print(1)" }, token);
			return new("", "end_turn");
		});
		using SqlSession session = host.Db.Open();
		string guest_conv = session.One("SELECT conversation_id FROM conversations WHERE kind='private' AND owner_person_id=(SELECT person_id FROM accounts WHERE role='guest')")!.Required("conversation_id");
		(await guest.PostAsJsonAsync($"/api/conversations/{guest_conv}/messages", new { ClientMsgId = Database.Id(), Text = "run shell" }, Database.Json)).EnsureSuccessStatusCode();
		await WaitTracesAsync(host, 1);
		Assert.NotNull(guest_tools);
		Assert.DoesNotContain(guest_tools!, t => t.Name is "shell_exec" or "python_run");
		Assert.NotNull(shell_res?["error"]);
		Assert.NotNull(py_res?["error"]);

		// 2. Trusted /api/status hides admin-only operational metrics.
		JsonObject trusted_status = (await trusted.GetFromJsonAsync<JsonObject>("/api/status"))!;
		Assert.Null(trusted_status["queues"]);
		Assert.Null(trusted_status["usage_today"]);
		Assert.Null(trusted_status["storage"]);
		Assert.NotNull(trusted_status["engine"]?["since"]);

		// 3. QuotaService counts anonymous external speakers in guest shared pool.
		host.Services.GetRequiredService<RuntimeConfig>().Patch(new JsonObject { ["quotas"] = new JsonObject { ["guest_shared_pool_daily"] = 2 } });
		Mio.Core.Security.QuotaService quotas = host.Services.GetRequiredService<Mio.Core.Security.QuotaService>();
		Assert.True(quotas.TryRecord("chat", conversation_id: "conv:group:test"));
		Assert.False(quotas.TryRecord("chat", conversation_id: "conv:group:test"));

		// 4. AppendInbound persists attachments.
		ChatRepository repo = host.Services.GetRequiredService<ChatRepository>();
		Message inbound = repo.AppendInbound("conv:owner", "qq", "qq-main", "12345", "Tester", "[图片]", "ev-media-1", [new Upload("pic.png", "image/png", [137, 80, 78, 71])]);
		Assert.Equal(1, session.Count("SELECT count(*) FROM attachments WHERE message_id=$p0 AND kind='image'", inbound.MessageId));

		// 5. MemoryConsolidator writes turn_traces entry.
		engine.Scripts.Enqueue((_, _, _) => Task.FromResult(new TurnResult("""{"episodes":[],"reinforcements":[],"fact_updates":[]}""", "end_turn")));
		await host.Services.GetRequiredService<MemoryConsolidator>().ConsolidateNowAsync(force: true, CancellationToken.None);
		Assert.True(session.Count("SELECT count(*) FROM turn_traces WHERE trigger_kind='memory_consolidation'") >= 1);

		// 6. Login rate limiter returns 429 after 10 consecutive failures.
		using HttpClient attacker = host.Client();
		for (int i = 0; i < 10; i++) {
			HttpResponseMessage fail = await attacker.PostAsJsonAsync("/api/auth/login", new { Username = "owner", Password = "wrong-password" });
			Assert.Equal(HttpStatusCode.Unauthorized, fail.StatusCode);
		}
		HttpResponseMessage throttled = await attacker.PostAsJsonAsync("/api/auth/login", new { Username = "owner", Password = "wrong-password" });
		Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);

		// 7. Public /healthz endpoint responds 200 OK.
		(await attacker.GetAsync(HostContract.HEALTH_PATH)).EnsureSuccessStatusCode();

		// 8. Non-owner contacts_list strips private notes and external bindings of other persons.
		host.Services.GetRequiredService<RuntimeConfig>().Patch(new JsonObject { ["quotas"] = new JsonObject { ["guest_shared_pool_daily"] = 50 } });
		JsonNode? guest_contacts = null;
		engine.Scripts.Enqueue(async (request, _, token) => {
			guest_contacts = await request.InvokeAsync("contacts_list", new JsonObject(), token);
			return new("", "end_turn");
		});
		string owner_id = session.One("SELECT person_id FROM accounts WHERE role='owner'")!.Required("person_id");
		session.Execute("UPDATE persons SET notes='绝密私人备注' WHERE person_id=$p0", owner_id);
		int before_traces = (int)session.Count("SELECT count(*) FROM turn_traces");
		(await guest.PostAsJsonAsync($"/api/conversations/{guest_conv}/messages", new { ClientMsgId = Database.Id(), Text = "查联系人" }, Database.Json)).EnsureSuccessStatusCode();
		await WaitTracesAsync(host, before_traces + 1);
		Assert.NotNull(guest_contacts);
		Assert.DoesNotContain("绝密私人备注", guest_contacts!.ToJsonString(TurnRequest.PromptJson));
	}
}
