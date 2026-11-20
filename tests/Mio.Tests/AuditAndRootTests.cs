using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Storage;
using Xunit;

namespace Mio.Tests;

public sealed class AuditAndRootTests {
	private static async Task<JsonObject> Read(HttpResponseMessage response) {
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
	}

	[Fact]
	public async Task RootWithPersonHasFullPowerDistinctAuditTrailAndSanitizedPasswords() {
		await using var host = new TestHost();
		using HttpClient root = await host.LoginAsync("root");
		using HttpClient owner = await host.LoginAsync("owner");

		JsonObject created = await Read(await root.PostAsJsonAsync("/api/admin/accounts", new {
			Username = "Gemini",
			Role = "root",
			Password = "super-secret-password",
			DisplayName = "Gemini"
		}, Database.Json));
		Assert.Equal("root", created.Required("role"));
		string gemini_person = created.Required("person_id");

		using HttpClient gemini = host.Client();
		(await gemini.PostAsJsonAsync("/api/auth/login", new { Username = "Gemini", Password = "super-secret-password" }, Database.Json)).EnsureSuccessStatusCode();

		// Full root capabilities (admin + persona + config)
		JsonObject overview = await Read(await gemini.GetAsync("/api/admin/overview"));
		Assert.Contains(overview["accounts"]!.AsArray(), item => (string?)item?["username"] == "Gemini");

		JsonObject gemini_persona = await Read(await gemini.PutAsJsonAsync("/api/persona", new { Body = "Gemini draft", Reason = "协同修订" }, Database.Json));
		Assert.Equal("root", gemini_persona.Required("editor_kind"));
		Assert.Equal("Gemini", gemini_persona.Required("editor_username"));

		JsonObject owner_persona = await Read(await owner.PutAsJsonAsync("/api/persona", new { Body = "Owner draft", Reason = "本人微调" }, Database.Json));
		Assert.Equal("owner", owner_persona.Required("editor_kind"));
		Assert.Equal("owner", owner_persona.Required("editor_username"));

		await Read(await gemini.PatchAsJsonAsync("/api/config", new { chat = new { recent_window_size = 20 } }, Database.Json));

		// Independent private conversation for Gemini; read-only access to conv:owner so owner unified stream is never polluted
		JsonArray convs = (await Read(await gemini.GetAsync("/api/conversations")))["items"]!.AsArray();
		string gemini_conv = "conv:person:" + gemini_person;
		Assert.Equal(gemini_conv, (string?)convs[0]?["conversation_id"]);
		Assert.True((bool)convs[0]!["can_send"]!);
		Assert.False((bool)convs.Single(item => (string?)item?["conversation_id"] == "conv:owner")!["can_send"]!);
		Assert.Equal(HttpStatusCode.Accepted, (await gemini.PostAsJsonAsync($"/api/conversations/{gemini_conv}/messages", new { ClientMsgId = Database.Id(), Text = "你好澪，我是 Gemini" }, Database.Json)).StatusCode);
		Assert.Equal(HttpStatusCode.Forbidden, (await gemini.PostAsJsonAsync("/api/conversations/conv:owner/messages", new { ClientMsgId = Database.Id(), Text = "不应污染主线" }, Database.Json)).StatusCode);

		// Audit trail clearly distinguishes actors and scrubs passwords
		JsonArray gemini_logs = (await Read(await owner.GetAsync("/api/audit-logs?actor=Gemini")))["items"]!.AsArray();
		Assert.Contains(gemini_logs, row => (string?)row?["action"] == "persona.update");
		Assert.Contains(gemini_logs, row => (string?)row?["action"] == "config.patch");
		Assert.Contains(gemini_logs, row => (string?)row?["action"] == "auth.login");

		JsonArray root_logs = (await Read(await owner.GetAsync("/api/audit-logs?actor=root")))["items"]!.AsArray();
		Assert.Contains(root_logs, row => (string?)row?["action"] == "admin.account.create");
		Assert.DoesNotContain("super-secret-password", root_logs.ToJsonString());
	}
}
