using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Storage;
using Xunit;

namespace Mio.Tests;

public sealed class ManagementTests {
	private static async Task<JsonObject> Read(HttpResponseMessage response) {
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
	}

	[Fact]
	public async Task RootManagesPeopleBindingsGroupsAndOwnerArchives() {
		await using var host = new TestHost();
		using HttpClient root = await host.LoginAsync("root");
		using HttpClient owner = await host.LoginAsync("owner");
		JsonObject account = await Read(await root.PostAsJsonAsync("/api/admin/accounts", new { Username = "friend", Role = "trusted", Password = "test password", DisplayName = "Friend" }, Database.Json));
		string person_id = account.Required("person_id");
		var changes = new { PreferredName = "朋友", SyncProactiveChannels = new[] { "sample" }, DailyQuotaOverride = 2, UseSharedPool = true };
		JsonObject person = await Read(await root.PatchAsJsonAsync("/api/admin/persons/" + person_id, changes, Database.Json));
		Assert.Equal("朋友", person.Required("preferred_name"));
		Assert.Equal("sample", (string?)person["sync_proactive_channels"]?[0]);
		var entry = new { PersonId = person_id, ChannelType = "sample", ExternalUserId = "user" };
		JsonObject binding = await Read(await root.PostAsJsonAsync("/api/admin/bindings", entry, Database.Json));
		Assert.Equal(HttpStatusCode.Conflict, (await root.PostAsJsonAsync("/api/admin/bindings", entry, Database.Json)).StatusCode);
		Assert.Equal(HttpStatusCode.NoContent, (await root.DeleteAsync("/api/admin/bindings/" + binding.Required("binding_id"))).StatusCode);
		JsonObject group = await Read(await root.PostAsJsonAsync("/api/admin/groups", new { Title = "Room", ChannelType = "sample", ExternalConversationId = "room", GroupManagerPersonId = person_id }, Database.Json));
		string id = group.Required("conversation_id");
		Assert.Equal("scope:group:sample:room", group.Required("isolation_scope_id"));
		await Read(await root.PatchAsJsonAsync("/api/admin/groups/" + id, new { Title = "Renamed", QuotaPolicy = new { Enabled = true } }, Database.Json));
		JsonObject overview = await Read(await root.GetAsync("/api/admin/overview"));
		Assert.False((bool)overview["bindings"]![0]!["active"]!);
		Assert.Equal("Renamed", (string?)overview["groups"]?[0]?["title"]);
		Assert.DoesNotContain("password", overview.ToJsonString());
		JsonArray archive = (await Read(await owner.GetAsync("/api/conversations")))["items"]!.AsArray();
		Assert.Equal("conv:owner", (string?)archive[0]?["conversation_id"]);
		Assert.False((bool)archive.Single(item => (string?)item?["conversation_id"] == id)!["can_send"]!);
		Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync("/api/conversations/" + id + "/messages", new { ClientMsgId = Database.Id(), Text = "test" }, Database.Json)).StatusCode);
	}

	[Fact]
	public async Task ObservatoryReadsStoredDataAndKeepsVersionHistory() {
		await using var host = new TestHost();
		using HttpClient owner = await host.LoginAsync("owner");
		using HttpClient root = await host.LoginAsync("root");
		string now = host.Db.Now;
		using (SqlSession session = host.Db.Open()) {
			session.Execute("INSERT INTO memory_episodes(episode_id,audience_scope,title,vivid_text,hazy_text,faint_text,importance,half_life_days,occurred_at,last_reinforced_at,created_at,updated_at) VALUES('episode','scope:owner','bridge','vivid','hazy','faint',0.5,24.5,$p0,$p0,$p0,$p0)", now);
			session.Execute("INSERT INTO memory_facts(fact_id,audience_scope,category,subject,body,state,valid_from,created_at,updated_at) VALUES('fact','scope:owner','fact','subject','body','active',$p0,$p0,$p0)", now);
			session.Execute("INSERT INTO turn_traces(trace_id,conversation_id,isolation_scope_id,trigger_kind,started_at,engine_name,model_input_json,injected_memories_json,mounted_tools_json) VALUES('trace','conv:owner','scope:owner','user_message',$p0,'test','{\"context_header\":\"test input\"}','[]','[]')", now);
			session.Execute("INSERT INTO reminders(reminder_id,purpose,topic,due_at,status,created_at) VALUES('reminder','reminder','meeting',$p0,'pending',$p0)", now);
			session.Execute("INSERT INTO initiative_events(event_id,trigger_kind,triggered_at,decision_summary,action_taken) VALUES('event','test',$p0,'test record','none')", now);
		}
		Assert.Equal("vivid", (string?)(await Read(await owner.GetAsync("/api/memory/episodes?q=bridge")))["items"]?[0]?["current_tier"]);
		await Read(await owner.PatchAsJsonAsync("/api/memory/episodes/episode", new { Disabled = true }, Database.Json));
		Assert.Empty((await Read(await owner.GetAsync("/api/memory/episodes")))["items"]!.AsArray());
		JsonObject fact = await Read(await owner.PatchAsJsonAsync("/api/memory/facts/fact", new { Body = "revised", State = "disabled" }, Database.Json));
		Assert.Equal("revised", fact.Required("body"));
		Assert.Empty((await Read(await owner.GetAsync("/api/memory/facts")))["items"]!.AsArray());
		Assert.Single((await Read(await owner.GetAsync("/api/memory/facts?include_inactive=true")))["items"]!.AsArray());
		Assert.Equal("trace", (string?)(await Read(await owner.GetAsync("/api/traces?conversation_id=conv:owner")))["items"]?[0]?["trace_id"]);
		Assert.Equal("test input", (string?)(await Read(await owner.GetAsync("/api/traces/trace")))["model_input"]?["context_header"]);
		JsonObject root_edit = await Read(await root.PutAsJsonAsync("/api/persona", new { Body = "root-edit", Reason = "root" }, Database.Json));
		Assert.Equal("root", root_edit.Required("editor_kind"));
		Assert.Equal("root", root_edit.Required("editor_username"));
		foreach (string version in new[] { "first", "second" }) {
			await Read(await owner.PutAsJsonAsync("/api/persona", new { Body = version, Reason = "edit" }, Database.Json));
		}
		JsonObject restored = await Read(await owner.PostAsJsonAsync("/api/persona/rollback", new { TargetVersion = 2, Reason = "restore" }, Database.Json));
		Assert.Equal(4, (int?)restored["version"]);
		Assert.Equal(3, (int?)restored["parent_version"]);
		Assert.Equal("first", (await Read(await owner.GetAsync("/api/persona"))).Required("body"));
		Assert.Equal(4, (await Read(await owner.GetAsync("/api/persona/versions")))["items"]!.AsArray().Count);
		JsonObject poi = await Read(await owner.PostAsJsonAsync("/api/initiative/poi", new { Title = "explore" }, Database.Json));
		string route = "/api/initiative/poi/" + poi.Required("poi_id");
		await Read(await owner.PatchAsJsonAsync(route, new { Status = "archived" }, Database.Json));
		Assert.Empty((await Read(await owner.GetAsync("/api/initiative/poi")))["items"]!.AsArray());
		Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(route)).StatusCode);
		Assert.Equal("event", (string?)(await Read(await owner.GetAsync("/api/initiative/events")))["items"]?[0]?["event_id"]);
		Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync("/api/reminders/reminder")).StatusCode);
		Assert.Equal("reminder", (string?)(await Read(await owner.GetAsync("/api/reminders?status=cancelled")))["items"]?[0]?["reminder_id"]);
	}

	[Fact]
	public async Task ConcurrentRetriesProduceOneMessageAndOneOriginalResponse() {
		await using var host = new TestHost();
		using HttpClient owner = await host.LoginAsync("owner");
		var request = new { ClientMsgId = Database.Id(), Text = "retry" };
		HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(index => owner.PostAsJsonAsync("/api/conversations/conv:owner/messages", request, Database.Json)));
		Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Accepted);
		Assert.Equal(5, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
		using SqlSession session = host.Db.Open();
		Assert.Equal(1, session.Count("SELECT count(*) FROM messages"));
	}
}
