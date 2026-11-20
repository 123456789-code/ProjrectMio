using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Mio.Core;
using Mio.Core.Chat;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Plugins;
using Mio.Core.Security;
using Mio.Core.Storage;
using Xunit;

namespace Mio.Tests;

public sealed class Stage2Tests {
	private sealed class FakeEngine : IAgentEngine {
		private readonly ConcurrentDictionary<string, string> Sessions = new();
		private int Sequence;
		public ConcurrentQueue<Func<TurnRequest, JsonObject, CancellationToken, Task<TurnResult>>> Scripts { get; } = new();
		public string Name => "deterministic";
		public bool Ready => true;
		public int ActiveScopeCount => Sessions.Count;
		public Task<TurnResult> RunTurnAsync(TurnRequest request, CancellationToken token) {
			bool fresh = !Sessions.TryGetValue(request.Scope, out string? id);
			id ??= Sessions[request.Scope] = "session-" + Interlocked.Increment(ref Sequence);
			JsonObject input = request.BuildInput(id, fresh);
			return Scripts.TryDequeue(out var script) ? script(request, input, token) : Task.FromResult(new TurnResult("plain reply", "end_turn"));
		}
		public Task RotateScopeAsync(string scope, CancellationToken token) {
			Sessions.TryRemove(scope, out _);
			return Task.CompletedTask;
		}
		public Task RestartAsync(CancellationToken token) {
			Sessions.Clear();
			return Task.CompletedTask;
		}
	}

	private static TestHost Host(FakeEngine engine, IChannelPlugin? channel = null) {
		var host = new TestHost(services => {
			services.AddSingleton<IAgentEngine>(engine);
			if (channel is not null) {
				services.AddSingleton(channel);
			}
		});
		host.Services.GetRequiredService<RuntimeConfig>().Patch(new JsonObject { ["chat"] = new JsonObject { ["debounce_ms"] = 0, ["max_debounce_ms"] = 0 } });
		return host;
	}

	private static async Task SendAsync(HttpClient client, string text) {
		using HttpResponseMessage response = await client.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = text }, Database.Json);
		Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
	}

	private static async Task<List<JsonObject>> TracesAsync(TestHost host, int count) {
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		using SqlSession session = host.Db.Open();
		while (true) {
			List<JsonObject> rows = session.Rows("SELECT * FROM turn_traces WHERE completed_at IS NOT NULL ORDER BY rowid");
			if (rows.Count >= count) {
				Assert.All(rows, row => Assert.Null(row["error_message"]));
				return rows;
			}
			await Task.Delay(10, timeout.Token);
		}
	}

	[Fact]
	public async Task NaturalChatSendsViaToolOnlyAndTreatsPlainTextAsSilent() {
		var engine = new FakeEngine();
		await using TestHost host = Host(engine);
		using HttpClient owner = await host.LoginAsync("owner");
		engine.Scripts.Enqueue(async (request, _, token) => {
			await request.InvokeAsync("send_message", new JsonObject { ["text"] = "single reply" }, token);
			return new("ignored plain text", "end_turn");
		});
		await SendAsync(owner, "single");
		await TracesAsync(host, 1);
		engine.Scripts.Enqueue(async (request, _, token) => {
			foreach (string text in new[] { "first", "second" }) {
				await request.InvokeAsync("send_message", new JsonObject { ["text"] = text }, token);
			}
			return new("duplicate draft", "end_turn");
		});
		await SendAsync(owner, "multiple");
		await TracesAsync(host, 2);
		engine.Scripts.Enqueue((_, _, _) => Task.FromResult(new TurnResult("internal thought without send_message", "end_turn")));
		await SendAsync(owner, "silence");
		List<JsonObject> rows = await TracesAsync(host, 3);
		Assert.Equal(2, rows[1]["tool_calls"]!.AsArray().Count);
		Assert.Empty(rows[2]["output_messages"]!.AsArray());
		using SqlSession session = host.Db.Open();
		Assert.Equal(["single reply", "first", "second"], session.Rows("SELECT content_text FROM messages WHERE sender_kind='mio' ORDER BY rowid").Select(row => row.Required("content_text")));
	}

	[Fact]
	public async Task InterruptedTurnCarriesExactSentReceiptAndNewMessage() {
		var engine = new FakeEngine();
		await using TestHost host = Host(engine);
		using HttpClient owner = await host.LoginAsync("owner");
		var sent = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
		engine.Scripts.Enqueue(async (request, _, token) => {
			sent.SetResult(await request.InvokeAsync("send_message", new JsonObject { ["text"] = "已经送达" }, token));
			await Task.Delay(Timeout.Infinite, token);
			return new("", "end_turn");
		});
		await SendAsync(owner, "start");
		JsonNode? receipt = await sent.Task.WaitAsync(TimeSpan.FromSeconds(5));
		Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync("/api/control/restart-kernel", null)).StatusCode);
		await SendAsync(owner, "follow up");
		List<JsonObject> rows = await TracesAsync(host, 2);
		Assert.Equal("interrupted", rows[0].Required("stop_reason"));
		Assert.True(JsonNode.DeepEquals(receipt, rows[1]["model_input"]!["already_sent"]![0]));
		Assert.Equal("follow up", (string?)rows[1]["model_input"]!["messages"]![0]!["content_text"]);
	}

	[Fact]
	public async Task ChannelInboundUsesSeparateSessionAndAudience() {
		var engine = new FakeEngine();
		await using TestHost host = Host(engine);
		using HttpClient owner = await host.LoginAsync("owner");
		using SqlSession session = host.Db.Open();
		session.Execute("INSERT INTO conversations(conversation_id,kind,isolation_scope_id,title,created_at,updated_at) VALUES('conv:g','group','scope:group:test:g','group',$p0,$p0)", host.Db.Now);
		session.Execute("INSERT INTO memory_episodes(episode_id,audience_scope,title,vivid_text,hazy_text,faint_text,importance,half_life_days,occurred_at,last_reinforced_at,created_at,updated_at) VALUES('ep','scope:owner','secret-episode','vivid','hazy','faint',1,10,$p0,$p0,$p0,$p0)", host.Db.Now);
		session.Execute("INSERT INTO memory_facts(fact_id,audience_scope,category,subject,body,state,valid_from,created_at,updated_at) VALUES('f','scope:owner','fact','secret-fact','hidden','active',$p0,$p0,$p0)", host.Db.Now);
		await SendAsync(owner, "private");
		await TracesAsync(host, 1);
		host.Services.GetRequiredService<ChannelContext>().Inbound.AppendInbound("conv:g", "sample", "main", "guest", "Guest", "group message", "event");
		List<JsonObject> rows = await TracesAsync(host, 2);
		Assert.Equal(2, rows[0]["injected_memories"]!.AsArray().Count);
		Assert.Empty(rows[1]["injected_memories"]!.AsArray());
		Assert.DoesNotContain("secret-", rows[1]["model_input"]!.ToJsonString());
		Assert.NotEqual(rows[0].Required("session_id"), rows[1].Required("session_id"));
	}

	[Fact]
	public async Task ToolsPersistHistoryRotateAndDeliver() {
		var engine = new FakeEngine();
		var plugin = new PluginTests.SampleChannel();
		await using TestHost host = Host(engine, plugin);
		using HttpClient owner = await host.LoginAsync("owner");
		using SqlSession session = host.Db.Open();
		string person = session.One("SELECT person_id FROM accounts WHERE role='owner'")!.Required("person_id");
		session.Execute("UPDATE persons SET sync_proactive_channels_json='[\"sample\"]' WHERE person_id=$p0", person);
		session.Execute("INSERT INTO channel_bindings(binding_id,person_id,channel_type,channel_instance_id,external_user_id,created_at) VALUES('binding',$p0,'sample','sample-main','destination',$p1)", person, host.Db.Now);
		await host.Services.GetRequiredService<PluginHost>().SetAsync(plugin.ChannelId, true, CancellationToken.None);
		engine.Scripts.Enqueue(async (request, _, token) => {
			async Task<JsonNode?> ToolAsync(string name, string json) {
				JsonNode? result = await request.InvokeAsync(name, JsonNode.Parse(json)!.AsObject(), token);
				Assert.False(result is JsonObject obj && obj.ContainsKey("error"), result?.ToJsonString());
				return result;
			}
			await ToolAsync("persona_update", """{"mode":"replace","body":"first persona","reason":"rewrite"}""");
			await ToolAsync("persona_update", """{"mode":"patch","find":"first","body":"second","reason":"edit"}""");
			JsonNode? history = await ToolAsync("history_search", """{"query":"archive"}""");
			Assert.Equal("[历史档案]", (string?)history![0]!["source"]);
			Assert.NotEmpty((await ToolAsync("contacts_list", "{}"))!.AsArray());
			await ToolAsync("fact_commit", """{"action":"upsert","fact_id":"sample","subject":"memory","body":"value"}""");
			await ToolAsync("fact_commit", """{"action":"disable","fact_id":"sample"}""");
			await ToolAsync("poi_manage", """{"action":"upsert","poi_id":"poi","title":"music"}""");
			await ToolAsync("poi_manage", """{"action":"status","poi_id":"poi","status":"done"}""");
			Assert.Single((await ToolAsync("poi_manage", """{"action":"list"}"""))!.AsArray());
			await ToolAsync("poi_manage", """{"action":"delete","poi_id":"poi"}""");
			foreach (string at in new[] { "10m", "2h", "1d", "2026-11-22 09:15", "2026-11-22 09:15:11", "2026-11-22T09:15:11Z" }) {
				JsonNode? wake = await ToolAsync("schedule_wake", JsonSerializer.Serialize(new { Action = "create", Topic = "listen", At = at }, Database.Json));
				await ToolAsync("schedule_wake", JsonSerializer.Serialize(new { Action = "cancel", ReminderId = wake!["reminder_id"] }, Database.Json));
			}
			await ToolAsync("quiet_until", """{"at":"1d"}""");
			await ToolAsync("send_message", """{"text":"delivered","recipient":{"person_id":"owner"}}""");
			return new("", "end_turn");
		});
		await SendAsync(owner, "archive");
		await TracesAsync(host, 1);
		await SendAsync(owner, "rotated");
		List<JsonObject> traces = await TracesAsync(host, 2);
		Assert.NotEqual(traces[0].Required("session_id"), traces[1].Required("session_id"));
		Assert.NotEmpty(traces[1]["model_input"]!["recent_window"]!.AsArray());
		Assert.Equal(["first persona", "second persona"], session.Rows("SELECT body FROM persona_versions WHERE editor_kind='mio' ORDER BY version").Select(row => row.Required("body")));
		Assert.Equal("disabled", session.One("SELECT state FROM memory_facts")!.Required("state"));
		Assert.Equal(6, session.Count("SELECT count(*) FROM reminders WHERE status='cancelled'"));
		Assert.NotNull(host.Services.GetRequiredService<RuntimeConfig>().Read()["initiative"]!["quiet_until"]);
		Assert.Contains(plugin.Sent, message => message.ConversationId == "conv:owner" && message.TargetAddress == "destination" && message.Text == "delivered");
		Assert.Equal("accepted", session.One("SELECT status FROM deliveries ORDER BY rowid LIMIT 1")!.Required("status"));
		Assert.Single(plugin.Sent);
	}

	[Fact]
	public async Task ApprovalWaitsForAdminOrMatchingWindow() {
		await using var host = new TestHost();
		using HttpClient owner = await host.LoginAsync("owner");
		ApprovalService approvals = host.Services.GetRequiredService<ApprovalService>();
		string Request(bool read_only) {
			return approvals.Request(null, "sample", [], "test", "scope:owner", read_only, host.Clock.Instant.AddHours(1)).Required("approval_id");
		}
		foreach (string decision in new[] { "approve", "deny" }) {
			string id = Request(false);
			Task<bool> wait = approvals.WaitForResolutionAsync(id, CancellationToken.None);
			Assert.False(wait.IsCompleted);
			(await owner.PostAsJsonAsync("/api/approvals/" + id + "/resolve", new { Decision = decision }, Database.Json)).EnsureSuccessStatusCode();
			Assert.Equal(decision == "approve", await wait);
		}
		(await owner.PostAsJsonAsync("/api/approvals/auto-window", new { DurationMinutes = 5, Scope = "territory_external_readonly", Reason = "test" }, Database.Json)).EnsureSuccessStatusCode();
		Task<bool> automatic = approvals.WaitForResolutionAsync(Request(true), CancellationToken.None);
		Assert.True(automatic.IsCompletedSuccessfully);
		Assert.True(await automatic);
	}

	[Fact]
	public async Task BatchingChargesTheSpeakerAndHonorsSharedQuota() {
		var engine = new FakeEngine();
		await using TestHost host = Host(engine);
		using HttpClient guest = await host.LoginAsync("guest");
		using SqlSession session = host.Db.Open();
		host.Services.GetRequiredService<RuntimeConfig>().Patch(JsonNode.Parse("""{"chat":{"debounce_ms":250,"max_debounce_ms":500},"quotas":{"guest_shared_pool_daily":1}}""")!.AsObject());
		string conversation = session.One("SELECT conversation_id FROM conversations WHERE kind='private'")!.Required("conversation_id");
		async Task PostAsync(string text) {
			(await guest.PostAsJsonAsync("/api/conversations/" + conversation + "/messages", new { ClientMsgId = Database.Id(), Text = text }, Database.Json)).EnsureSuccessStatusCode();
		}
		await PostAsync("first");
		await PostAsync("second");
		List<JsonObject> first = await TracesAsync(host, 1);
		Assert.Equal(2, first[0]["model_input"]!["messages"]!.AsArray().Count);
		await PostAsync("third");
		List<JsonObject> all = await TracesAsync(host, 2);
		Assert.Equal("quota_exceeded", all[1].Required("stop_reason"));
		Assert.Equal(1, session.Count("SELECT count(*) FROM usage_records WHERE category='chat' AND counted_in_shared_pool=1"));
	}

	[Fact]
	public async Task InternalMcpRejectsRemoteForwardedAndUnauthenticatedRequests() {
		await using var host = new TestHost();
		using HttpClient client = host.Client();
		foreach (string header in new[] { "Test-Remote", "X-Forwarded-For", "X-Mio-Tray-Secret" }) {
			using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/mcp") { Content = JsonContent.Create(new { Method = "tools/list" }) };
			request.Headers.Add(header, "invalid");
			if (header != "X-Mio-Tray-Secret") {
				request.Headers.Add("X-Mio-Tray-Secret", host.Secret.Text);
			}
			Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
		}
	}

	private sealed class StreamHandler : HttpMessageHandler {
		public List<JsonObject> Requests { get; } = [];
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation_token) {
			Assert.Equal("/v1/chat/completions", request.RequestUri!.AbsolutePath);
			Requests.Add((await request.Content!.ReadFromJsonAsync<JsonObject>(cancellation_token))!);
			string data = Requests.Count == 1 ? """
				data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"a","function":{"name":"lookup","arguments":""}}]}}]}
				data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":""}}]},"finish_reason":"tool_calls"}]}
				""" : """
				data: {"choices":[{"delta":{"content":"hello "}}]}
				data: {"choices":[{"delta":{"content":"there"},"finish_reason":"stop"}]}
				""";
			return new(HttpStatusCode.OK) { Content = new StringContent(data + "\ndata: [DONE]\n", Encoding.UTF8, "text/event-stream") };
		}
	}

	[Fact]
	public async Task DeepSeekStreamsAndContinuesWithToolResult() {
		using var handler = new StreamHandler();
		using var client = new HttpClient(handler);
		var engine = new DeepSeekApiEngine(new EngineOptions { Model = "mock", DeepSeekApiBaseUrl = "https://mock.invalid/v1" }, client);
		var chunks = new List<string>();
		var request = new TurnRequest {
			Scope = "scope:owner", TraceId = "trace", Tools = [new ToolDefinition { Name = "lookup", Provider = "test", Description = "test", Category = "test", InputSchema = new JsonObject { ["type"] = "object" } }],
			BuildInput = (_, fresh) => new JsonObject { ["fresh"] = fresh }, Stream = chunk => chunks.Add(chunk.Text),
			InvokeAsync = (name, args, _) => {
				Assert.Equal("lookup", name);
				Assert.Empty(args);
				return Task.FromResult<JsonNode?>("tool result");
			}
		};
		TurnResult result = await engine.RunTurnAsync(request, CancellationToken.None);
		Assert.Equal("hello there", result.Text);
		Assert.Equal(["hello ", "there"], chunks);
		JsonNode tool = handler.Requests[1]["messages"]![2]!;
		Assert.Equal("a", (string?)tool["tool_call_id"]);
		Assert.Contains("tool result", (string?)tool["content"]);
		await engine.RunTurnAsync(request, CancellationToken.None);
		Assert.Equal(5, handler.Requests[2]["messages"]!.AsArray().Count);
	}
}
