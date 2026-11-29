using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Mio.Core.Chat;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Initiative;
using Mio.Core.Memory;
using Mio.Core.Plugins;
using Mio.Core.Storage;
using Xunit;

namespace Mio.Tests;

public sealed class Stage3Tests {
	private const string ORIGINAL = "昨晚走错路在桥边买了瓶橘子汽水，意外挺好喝";
	private const string EMPTY = """{"episodes":[],"reinforcements":[],"fact_updates":[]}""";
	internal sealed class FakeEngine : IAgentEngine {
		public string Name => "stage3";
		public bool Ready => true;
		public int ActiveScopeCount => 0;
		public List<string> Rotations { get; } = [];
		public List<JsonObject> Inputs { get; } = [];
		public string Output { get; set; } = EMPTY;
		public Func<TurnRequest, CancellationToken, Task>? Tools { get; set; }

		public async Task<TurnResult> RunTurnAsync(TurnRequest request, CancellationToken token) {
			Inputs.Add(request.BuildInput(Database.Id(), true));
			if (request.Scope.StartsWith("scope:consolidator:", StringComparison.Ordinal)) {
				Assert.Empty(request.Tools);
			}
			else if (Tools is not null) {
				await Tools(request, token);
			}
			return new(Output, "end_turn");
		}

		public Task RotateScopeAsync(string scope, CancellationToken token) {
			Rotations.Add(scope);
			return Task.CompletedTask;
		}

		public Task RestartAsync(CancellationToken token) {
			return Task.CompletedTask;
		}
	}

	private static TestHost Host(FakeEngine engine, IChannelPlugin? plugin = null) {
		return new TestHost(services => {
			// Each experiment drives the same ticks explicitly at exact clock instants.
			services.Remove(services.Single(service => service.ImplementationType?.Name == "BackgroundLoops"));
			services.AddSingleton<IAgentEngine>(engine);
			if (plugin is not null) {
				services.AddSingleton(plugin);
			}
		});
	}

	private static string Message(TestHost host, string text, string sender = "person", string status = "sent") {
		string id = Database.Id();
		using SqlSession session = host.Db.Open();
		session.Execute("""
			INSERT INTO messages(message_id,conversation_id,isolation_scope_id,sender_kind,sender_person_id,sender_display_name,source_channel,content_text,status,created_at)
			VALUES($p0,'conv:owner','scope:owner',$p1,(SELECT person_id FROM accounts WHERE role='owner'),'主人','web',$p2,$p3,$p4)
			""", id, sender, text, status, host.Db.Now);
		return id;
	}

	private static JsonObject Episode(string title, string message, string now) {
		return new() {
			["title"] = title, ["vivid_text"] = ORIGINAL, ["hazy_text"] = "走错路碰上开心事", ["faint_text"] = "走错路小插曲",
			["importance"] = 0.5, ["source_message_ids"] = new JsonArray(message), ["keywords"] = "桥", ["occurred_at"] = now
		};
	}

	private static string Output(JsonArray? episodes = null, JsonArray? reinforcements = null, JsonArray? facts = null) {
		return new JsonObject { ["episodes"] = episodes ?? [], ["reinforcements"] = reinforcements ?? [], ["fact_updates"] = facts ?? [] }.ToJsonString();
	}

	[Fact]
	public async Task ForgettingChangesFullModelInputWhileOriginalRemainsSearchable() {
		var engine = new FakeEngine();
		await using TestHost host = Host(engine);
		using HttpClient owner = await host.LoginAsync("owner");
		string first = Message(host, ORIGINAL);
		string promise = Message(host, "周五看电影");
		engine.Output = Output([Episode("晚间散步", first, host.Db.Now)], facts: [new JsonObject {
			["action"] = "upsert", ["category"] = "commitment", ["subject"] = "电影", ["body"] = "周五看电影", ["source_message_ids"] = new JsonArray(promise)
		}]);
		using HttpResponseMessage response = await owner.PostAsync("/api/memory/consolidate-now", null);
		response.EnsureSuccessStatusCode();
		Assert.Equal(2, (int?)(await response.Content.ReadFromJsonAsync<JsonObject>())!["processed_messages"]);
		Assert.StartsWith("scope:consolidator:", Assert.Single(engine.Rotations));
		Assert.Equal(2, engine.Inputs[0]["messages"]!.AsArray().Count);

		engine.Output = "";
		async Task<JsonObject> InputAsync() {
			await host.Services.GetRequiredService<InitiativeScheduler>().TriggerNowAsync(CancellationToken.None);
			return engine.Inputs[^1];
		}
		async Task CheckAsync(string tier, string detail) {
			JsonObject input = await InputAsync();
			JsonNode episode = Assert.Single(input["memories"]!.AsArray(), memory => (string?)memory?["layer"] == "L2")!;
			Assert.Equal(tier, (string?)episode["rendered_tier"]);
			Assert.Contains(detail, (string?)episode["rendered_text"]);
			if (tier != "vivid") {
				Assert.DoesNotContain("橘子汽水", input.ToJsonString(TurnRequest.PromptJson));
			}
		}
		await CheckAsync("vivid", "橘子汽水");
		host.Clock.Instant = host.Clock.Instant.AddDays(20);
		await CheckAsync("hazy", "走错路碰上开心事");
		host.Clock.Instant = host.Clock.Instant.AddDays(50);
		await CheckAsync("faint", "走错路小插曲");
		host.Clock.Instant = host.Clock.Instant.AddDays(130);
		JsonNode? history = null;
		engine.Tools = async (request, token) => {
			history = await request.InvokeAsync("history_search", new JsonObject { ["query"] = "橘子汽水" }, token);
		};
		JsonObject faded = await InputAsync();
		Assert.DoesNotContain(faded["memories"]!.AsArray(), memory => (string?)memory?["layer"] == "L2");
		Assert.DoesNotContain("走错路", faded.ToJsonString(TurnRequest.PromptJson));
		Assert.DoesNotContain("橘子汽水", faded.ToJsonString(TurnRequest.PromptJson));
		Assert.Equal("[历史档案]", (string?)history![0]!["source"]);
		Assert.Equal(ORIGINAL, (string?)history[0]!["content_text"]);
		Assert.Contains("周五看电影", faded.ToJsonString(TurnRequest.PromptJson));
	}

	[Fact]
	public async Task ReinforcementExtendsClarityAndCorrectionsRotateConversation() {
		var engine = new FakeEngine();
		await using TestHost host = Host(engine);
		using HttpClient owner = await host.LoginAsync("owner");
		using SqlSession session = host.Db.Open();
		MemoryConsolidator memory = host.Services.GetRequiredService<MemoryConsolidator>();
		string first = Message(host, ORIGINAL);
		string sibling = Message(host, "另一次散步");
		string promise = Message(host, "周五看电影");
		engine.Output = Output([Episode("散步", first, host.Db.Now), Episode("另一天", sibling, host.Db.Now)], facts: [new JsonObject {
			["action"] = "upsert", ["fact_id"] = "promise", ["subject"] = "约定", ["body"] = "周五看电影", ["source_message_ids"] = new JsonArray(promise)
		}]);
		await memory.ConsolidateNowAsync(false, CancellationToken.None);
		host.Clock.Instant = host.Clock.Instant.AddDays(20);
		string updated = Message(host, "再想起散步。改成周六看电影");
		string id = session.One("SELECT episode_id FROM memory_episodes WHERE title='散步'")!.Required("episode_id");
		engine.Output = Output(reinforcements: [new JsonObject { ["episode_id"] = id, ["source_message_ids"] = new JsonArray(updated) }], facts: [new JsonObject {
			["action"] = "supersede", ["fact_id"] = "promise", ["body"] = "周六看电影", ["source_message_ids"] = new JsonArray(updated)
		}]);
		await memory.ConsolidateNowAsync(false, CancellationToken.None);
		Assert.Single(engine.Rotations, scope => scope == "scope:owner");
		Assert.Single(engine.Inputs[^1]["facts"]!.AsArray());
		Assert.Equal(2, engine.Inputs[^1]["episodes"]!.AsArray().Count);
		host.Clock.Instant = host.Clock.Instant.AddDays(20);
		engine.Output = "";
		InitiativeScheduler scheduler = host.Services.GetRequiredService<InitiativeScheduler>();
		await scheduler.TriggerNowAsync(CancellationToken.None);
		JsonObject input = engine.Inputs[^1];
		Assert.Contains(input["memories"]!.AsArray(), item => (string?)item?["title"] == "散步" && (string?)item["rendered_tier"] == "vivid");
		Assert.Contains(input["memories"]!.AsArray(), item => (string?)item?["title"] == "另一天" && (string?)item["rendered_tier"] == "hazy");
		Assert.DoesNotContain("周五看电影", input.ToJsonString(TurnRequest.PromptJson));
		Assert.Contains("周六看电影", input.ToJsonString(TurnRequest.PromptJson));
		string fact = session.One("SELECT fact_id FROM memory_facts WHERE state='active'")!.Required("fact_id");
		(await owner.PostAsJsonAsync("/api/auth/login", new { Username = "owner", Password = "test password" }, Database.Json)).EnsureSuccessStatusCode();
		(await owner.PatchAsJsonAsync("/api/memory/facts/" + fact, new { State = "disabled" }, Database.Json)).EnsureSuccessStatusCode();
		(await owner.PatchAsJsonAsync("/api/memory/episodes/" + id, new { Disabled = true }, Database.Json)).EnsureSuccessStatusCode();
		Assert.Equal(3, engine.Rotations.Count(scope => scope == "scope:owner"));
		await scheduler.TriggerNowAsync(CancellationToken.None);
		Assert.DoesNotContain("看电影", engine.Inputs[^1].ToJsonString(TurnRequest.PromptJson));
		Assert.DoesNotContain(engine.Inputs[^1]["memories"]!.AsArray(), item => (string?)item?["id"] == id);
	}

	[Fact]
	public async Task ConsolidatedDisableRotatesOnlyItsAudienceAndInvalidBatchRollsBack() {
		var engine = new FakeEngine();
		await using TestHost host = Host(engine);
		host.CreateAccount("owner");
		using SqlSession session = host.Db.Open();
		MemoryConsolidator memory = host.Services.GetRequiredService<MemoryConsolidator>();
		string source = Message(host, "喜欢安静");
		JsonObject fact = new() {
			["action"] = "upsert", ["fact_id"] = "preference", ["subject"] = "偏好", ["body"] = "喜欢安静", ["source_message_ids"] = new JsonArray(source)
		};
		engine.Output = Output(facts: [fact]);
		await memory.ConsolidateNowAsync(false, CancellationToken.None);
		string correction = Message(host, "请删除这个偏好");
		session.Execute("INSERT INTO memory_facts(fact_id,audience_scope,category,subject,body,state,valid_from,created_at,updated_at) VALUES('other','scope:group','fact','机密','不公开','active',$p0,$p0,$p0)", host.Db.Now);
		JsonObject disable = new() { ["action"] = "disable", ["fact_id"] = "preference", ["source_message_ids"] = new JsonArray(correction) };
		JsonObject foreign = disable.DeepClone().AsObject();
		foreign["fact_id"] = "other";
		engine.Output = Output(facts: [disable.DeepClone(), foreign]);
		await Assert.ThrowsAsync<DomainError>(() => memory.ConsolidateNowAsync(false, CancellationToken.None));
		Assert.Equal(2, session.Count("SELECT count(*) FROM memory_facts WHERE state='active'"));
		Assert.False((bool)session.One("SELECT consolidated FROM messages WHERE message_id=$p0", correction)!["consolidated"]!);
		Assert.DoesNotContain("不公开", engine.Inputs[^1].ToJsonString(TurnRequest.PromptJson));
		engine.Output = Output(facts: [disable]);
		await memory.ConsolidateNowAsync(false, CancellationToken.None);
		Assert.Equal("scope:owner", engine.Rotations[^1]);
		engine.Output = "";
		await host.Services.GetRequiredService<InitiativeScheduler>().TriggerNowAsync(CancellationToken.None);
		Assert.DoesNotContain("喜欢安静", engine.Inputs[^1].ToJsonString(TurnRequest.PromptJson));
		Assert.Equal("active", session.One("SELECT state FROM memory_facts WHERE fact_id='other'")!.Required("state"));
	}

	[Fact]
	public async Task LiveEligibilityDailyCapForceAndFailedOutputPreservePendingWork() {
		var engine = new FakeEngine();
		await using TestHost host = Host(engine);
		host.CreateAccount("owner");
		MemoryConsolidator memory = host.Services.GetRequiredService<MemoryConsolidator>();
		RuntimeConfig config = host.Services.GetRequiredService<RuntimeConfig>();
		config.Patch(JsonNode.Parse("""{"memory":{"batch_size":2,"daily_consolidation_cap":1}}""")!.AsObject());
		using SqlSession session = host.Db.Open();
		Message(host, "pending", status: "queued");
		Message(host, "system", "system");
		Message(host, "hello");
		Assert.False((await memory.TickAsync(CancellationToken.None)).Triggered);
		Message(host, "hi", "mio");
		Assert.Equal(2, (await memory.TickAsync(CancellationToken.None)).ProcessedMessages);
		string waiting = Message(host, "still waiting");
		Assert.False((await memory.ConsolidateNowAsync(false, CancellationToken.None)).Triggered);
		Assert.False((bool)session.One("SELECT consolidated FROM messages WHERE message_id=$p0", waiting)!["consolidated"]!);
		Assert.Equal(1, (await memory.ConsolidateNowAsync(true, CancellationToken.None)).ProcessedMessages);
		host.Clock.Instant = host.Clock.Instant.AddDays(1);
		Message(host, "after midnight");
		host.Clock.Instant = host.Clock.Instant.AddSeconds(300);
		config.Patch(JsonNode.Parse("""{"memory":{"consolidation_enabled":false}}""")!.AsObject());
		Assert.False((await memory.TickAsync(CancellationToken.None)).Triggered);
		config.Patch(JsonNode.Parse("""{"memory":{"consolidation_enabled":true}}""")!.AsObject());
		Assert.Equal(1, (await memory.TickAsync(CancellationToken.None)).ProcessedMessages);
		string failed = Message(host, "invalid");
		engine.Output = """{"episodes":[],"reinforcements":[],"fact_updates":"invalid"}""";
		await Assert.ThrowsAsync<JsonException>(() => memory.ConsolidateNowAsync(true, CancellationToken.None));
		Assert.False((bool)session.One("SELECT consolidated FROM messages WHERE message_id=$p0", failed)!["consolidated"]!);
		Assert.Equal(3, session.Count("SELECT count(*) FROM messages WHERE consolidated=0"));
		Assert.All(engine.Rotations, scope => Assert.StartsWith("scope:consolidator:", scope));
	}

	[Fact]
	public async Task InitiativeAndDueWakesDeliverAndRecordActualReceipts() {
		var engine = new FakeEngine {
			Output = "",
			Tools = (request, token) => request.InvokeAsync("send_message", new JsonObject { ["text"] = "问候" }, token)
		};
		var plugin = new PluginTests.SampleChannel();
		await using TestHost host = Host(engine, plugin);
		using HttpClient owner = await host.LoginAsync("owner");
		using SqlSession session = host.Db.Open();
		string person = session.One("SELECT owner_person_id FROM conversations WHERE conversation_id='conv:owner'")!.Required("owner_person_id");
		session.Execute("UPDATE persons SET sync_proactive_channels_json='[\"sample\"]' WHERE person_id=$p0", person);
		session.Execute("INSERT INTO channel_bindings(binding_id,person_id,channel_type,channel_instance_id,external_user_id,created_at) VALUES('binding',$p0,'sample','sample-main','dest',$p1)", person, host.Db.Now);
		await host.Services.GetRequiredService<PluginHost>().SetAsync(plugin.ChannelId, true, CancellationToken.None);
		foreach (string purpose in new[] { "reminder", "personal_wake" }) {
			session.Execute("INSERT INTO reminders(reminder_id,purpose,target_conversation_id,topic,due_at,status,created_at) VALUES($p0,$p0,'conv:owner','听歌',$p1,'pending',$p2)", purpose, Database.Format(host.Clock.Instant.AddMinutes(1)), host.Db.Now);
		}
		InitiativeScheduler scheduler = host.Services.GetRequiredService<InitiativeScheduler>();
		await scheduler.TickAsync(CancellationToken.None);
		Assert.Empty(plugin.Sent);
		using HttpResponseMessage response = await owner.PostAsync("/api/initiative/trigger-now", null);
		response.EnsureSuccessStatusCode();
		JsonObject result = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
		Assert.Equal("message_owner", session.One("SELECT action_taken FROM initiative_events WHERE trace_id=$p0 AND event_id=$p1", result["trace_id"], result["event_id"])!.Required("action_taken"));
		JsonObject details = JsonNode.Parse((string)engine.Inputs[0]["messages"]![0]!["content_text"]!)!.AsObject();
		Assert.Equal(2, details["pending_reminders"]!.AsArray().Count);
		Assert.Contains("sample-main", details["enabled_channels"]!.ToJsonString());
		host.Clock.Instant = host.Clock.Instant.AddMinutes(1);
		await scheduler.TickAsync(CancellationToken.None);
		await scheduler.TickAsync(CancellationToken.None);
		Assert.Equal(3, plugin.Sent.Count);
		Assert.All(plugin.Sent, msg => Assert.Equal("conv:owner", msg.ConversationId));
		Assert.Equal(2, session.Count("SELECT count(*) FROM reminders WHERE status='fired' AND fired_at=$p0", host.Db.Now));
		Assert.Equal(2, session.Count("SELECT count(*) FROM usage_records WHERE category='reminder'"));
		Assert.Equal(1, session.Count("SELECT count(*) FROM usage_records WHERE category='initiative'"));
		Assert.Equal(2, session.Count("SELECT count(*) FROM messages WHERE source_channel='reminder'"));
		Assert.Equal(1, session.Count("SELECT count(*) FROM messages WHERE source_channel='mio_initiative'"));
		Assert.Equal(3, session.Count("SELECT count(*) FROM initiative_events e JOIN deliveries d ON json_extract(e.delivery_ids_json,'$[0]')=d.delivery_id JOIN messages m ON d.message_id=m.message_id AND e.trace_id=m.trace_id WHERE d.status='accepted'"));
		Assert.Equal(2, session.Count("SELECT count(*) FROM initiative_events WHERE trigger_kind IN ('reminder','personal_wake')"));
	}

	[Fact]
	public async Task QuietRhythmAndSoftCooldownResumeWithTimeOrOwnerReply() {
		var engine = new FakeEngine {
			Output = "",
			Tools = (request, token) => request.InvokeAsync("send_message", new JsonObject { ["text"] = "主动打招呼" }, token)
		};
		await using TestHost host = Host(engine);
		host.CreateAccount("owner");
		RuntimeConfig config = host.Services.GetRequiredService<RuntimeConfig>();
		config.Patch(JsonNode.Parse("""{"initiative":{"min_interval_minutes":1,"max_interval_minutes":1,"min_idle_minutes":0,"unreplied_soft_limit":2,"unreplied_cooldown_minutes":10}}""")!.AsObject());
		config.Patch(new JsonObject { ["initiative"] = new JsonObject { ["quiet_until"] = Database.Format(host.Clock.Instant.AddMinutes(2)) } });
		using SqlSession session = host.Db.Open();
		InitiativeScheduler scheduler = host.Services.GetRequiredService<InitiativeScheduler>();
		async Task AdvanceAsync(int minutes) {
			host.Clock.Instant = host.Clock.Instant.AddMinutes(minutes);
			await scheduler.TickAsync(CancellationToken.None);
		}
		await AdvanceAsync(0);
		Assert.Equal(Database.Format(host.Clock.Instant.AddMinutes(1)), (string?)config.Read()["initiative"]!["next_wake_at"]);
		await AdvanceAsync(1);
		Assert.Empty(engine.Inputs);
		Assert.Equal(1, session.Count("SELECT count(*) FROM initiative_events WHERE skip_reason='quiet_until'"));
		await AdvanceAsync(1);
		await AdvanceAsync(1);
		await AdvanceAsync(1);
		Assert.Equal(2, engine.Inputs.Count);
		Assert.Equal(1, session.Count("SELECT count(*) FROM initiative_events WHERE action_taken='skipped' AND skip_reason='unreplied_cooldown'"));
		await AdvanceAsync(9);
		Assert.Equal(3, engine.Inputs.Count);
		await AdvanceAsync(1);
		Assert.Equal(3, engine.Inputs.Count);
		Message(host, "在呢");
		await AdvanceAsync(1);
		Assert.Equal(4, engine.Inputs.Count);
	}

	[Fact]
	public void OffPeakWakePolicyEnforcesWeekdayPeakAndBufferAndAllowsWeekends() {
		// 2026-11-23 is Monday in UTC+8.
		Assert.True(OffPeakWakePolicy.IsAllowed(DateTimeOffset.Parse("2026-11-23T08:44:59+08:00")));
		Assert.False(OffPeakWakePolicy.IsAllowed(DateTimeOffset.Parse("2026-11-23T08:45:00+08:00")));
		Assert.False(OffPeakWakePolicy.IsAllowed(DateTimeOffset.Parse("2026-11-23T11:59:59+08:00")));
		Assert.True(OffPeakWakePolicy.IsAllowed(DateTimeOffset.Parse("2026-11-23T12:00:00+08:00")));
		Assert.True(OffPeakWakePolicy.IsAllowed(DateTimeOffset.Parse("2026-11-23T13:44:59+08:00")));
		Assert.False(OffPeakWakePolicy.IsAllowed(DateTimeOffset.Parse("2026-11-23T13:45:00+08:00")));
		Assert.False(OffPeakWakePolicy.IsAllowed(DateTimeOffset.Parse("2026-11-23T17:59:59+08:00")));
		Assert.True(OffPeakWakePolicy.IsAllowed(DateTimeOffset.Parse("2026-11-23T18:00:00+08:00")));

		Assert.Equal(
			DateTimeOffset.Parse("2026-11-23T12:00:00+08:00").ToUniversalTime(),
			OffPeakWakePolicy.AlignToNextAllowed(DateTimeOffset.Parse("2026-11-23T08:45:00+08:00")));
		Assert.Equal(
			DateTimeOffset.Parse("2026-11-23T18:00:00+08:00").ToUniversalTime(),
			OffPeakWakePolicy.AlignToNextAllowed(DateTimeOffset.Parse("2026-11-23T13:50:00+08:00")));

		// 2026-11-28 (Saturday) and 2026-11-29 (Sunday) are off-peak all day.
		DateTimeOffset saturday_peak_hour = DateTimeOffset.Parse("2026-11-28T10:30:00+08:00");
		DateTimeOffset sunday_peak_hour = DateTimeOffset.Parse("2026-11-29T15:30:00+08:00");
		Assert.True(OffPeakWakePolicy.IsAllowed(saturday_peak_hour));
		Assert.True(OffPeakWakePolicy.IsAllowed(sunday_peak_hour));
		Assert.Equal(saturday_peak_hour.ToUniversalTime(), OffPeakWakePolicy.AlignToNextAllowed(saturday_peak_hour));
		Assert.Equal(sunday_peak_hour.ToUniversalTime(), OffPeakWakePolicy.AlignToNextAllowed(sunday_peak_hour));
	}

	[Fact]
	public async Task RhythmWakeIsForcedIntoOffPeakWithBufferWhileManualAndRemindersRunNormally() {
		var engine = new FakeEngine {
			Output = "",
			Tools = (request, token) => request.InvokeAsync("send_message", new JsonObject { ["text"] = "谷价唤醒" }, token)
		};
		await using TestHost host = Host(engine);
		host.CreateAccount("owner");
		RuntimeConfig config = host.Services.GetRequiredService<RuntimeConfig>();
		config.Patch(JsonNode.Parse("""{"initiative":{"active_start":"00:00","active_end":"23:00","min_interval_minutes":10,"max_interval_minutes":10,"min_idle_minutes":0,"unreplied_soft_limit":10}}""")!.AsObject());
		InitiativeScheduler scheduler = host.Services.GetRequiredService<InitiativeScheduler>();
		using SqlSession session = host.Db.Open();

		// Monday 08:40 +08:00 -> +10m would be 08:50 (inside 15m pre-peak buffer), must align to 12:00 +08:00.
		host.Clock.Instant = DateTimeOffset.Parse("2026-11-23T08:40:00+08:00").ToUniversalTime();
		await scheduler.TickAsync(CancellationToken.None);
		Assert.Equal(
			Database.Format(DateTimeOffset.Parse("2026-11-23T12:00:00+08:00").ToUniversalTime()),
			(string?)config.Read()["initiative"]!["next_wake_at"]);

		// Simulate an overdue next_wake_at during Monday 13:50 +08:00 (inside 15m pre-peak buffer before 14:00).
		host.Clock.Instant = DateTimeOffset.Parse("2026-11-23T13:50:00+08:00").ToUniversalTime();
		session.Execute("UPDATE kv_config SET value_json=$p0 WHERE key='initiative.next_wake_at'", JsonSerializer.Serialize(Database.Format(host.Clock.Instant.AddMinutes(-1))));
		await scheduler.TickAsync(CancellationToken.None);
		Assert.Empty(engine.Inputs);
		Assert.Equal(1, session.Count("SELECT count(*) FROM initiative_events WHERE trigger_kind='rhythm' AND action_taken='skipped' AND skip_reason='outside_off_peak_window'"));
		Assert.Equal(
			Database.Format(DateTimeOffset.Parse("2026-11-23T18:00:00+08:00").ToUniversalTime()),
			(string?)config.Read()["initiative"]!["next_wake_at"]);

		// Manual trigger and due reminder still execute during peak/buffer hours.
		await scheduler.TriggerNowAsync(CancellationToken.None);
		Assert.Single(engine.Inputs);
		session.Execute("INSERT INTO reminders(reminder_id,purpose,target_conversation_id,topic,due_at,status,created_at) VALUES('rem-peak','reminder','conv:owner','准点提醒',$p0,'pending',$p0)", host.Db.Now);
		await scheduler.TickAsync(CancellationToken.None);
		Assert.Equal(2, engine.Inputs.Count);
		Assert.Equal(1, session.Count("SELECT count(*) FROM reminders WHERE reminder_id='rem-peak' AND status='fired'"));

		// At 18:00 +08:00 (off-peak & inside active hours 00:00-23:00), rhythm wake executes.
		host.Clock.Instant = DateTimeOffset.Parse("2026-11-23T18:00:00+08:00").ToUniversalTime();
		await scheduler.TickAsync(CancellationToken.None);
		Assert.Equal(3, engine.Inputs.Count);

		// At 23:30 +08:00 (off-peak, but outside active_end 23:00), intersection still blocks with outside_active_hours.
		host.Clock.Instant = DateTimeOffset.Parse("2026-11-23T23:30:00+08:00").ToUniversalTime();
		await scheduler.TickAsync(CancellationToken.None);
		Assert.Equal(3, engine.Inputs.Count);
		Assert.Equal(1, session.Count("SELECT count(*) FROM initiative_events WHERE trigger_kind='rhythm' AND action_taken='skipped' AND skip_reason='outside_active_hours'"));
	}
}
