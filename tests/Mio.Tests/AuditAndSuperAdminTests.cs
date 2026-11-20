using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Mio.Core.Domain;
using Mio.Core.Storage;
using Xunit;

namespace Mio.Tests;

public sealed class AuditAndSuperAdminTests {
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

	[Fact]
	public void LegacyDatabasesUpgradeLosslesslyToFourRoleFullRootSchema() {
		string directory = Path.Combine(Path.GetTempPath(), "mio-upgrade-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);
		try {
			string file = Path.Combine(directory, "mio.sqlite");
			using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString())) {
				conn.Open();
				using SqliteCommand cmd = conn.CreateCommand();
				cmd.CommandText = """
					CREATE TABLE persons (person_id TEXT PRIMARY KEY NOT NULL, display_name TEXT NOT NULL, preferred_name TEXT, notes TEXT NOT NULL DEFAULT '', preferred_channel TEXT NOT NULL DEFAULT 'web', sync_proactive_channels_json TEXT NOT NULL DEFAULT '[]', daily_quota_override INTEGER, use_shared_pool INTEGER, created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
					CREATE TABLE accounts (account_id TEXT PRIMARY KEY NOT NULL, username TEXT NOT NULL UNIQUE, password_hash BLOB NOT NULL, password_salt BLOB NOT NULL, role TEXT NOT NULL CHECK (role IN ('superadmin','root','owner','trusted','guest')), person_id TEXT REFERENCES persons(person_id) CHECK ((role='root')=(person_id IS NULL)), session_epoch INTEGER NOT NULL DEFAULT 1, disabled INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
					CREATE TABLE persona_versions (version INTEGER PRIMARY KEY AUTOINCREMENT, body TEXT NOT NULL, editor_kind TEXT NOT NULL CHECK (editor_kind IN ('superadmin','root','owner','mio','migration')), editor_account_id TEXT REFERENCES accounts(account_id), editor_username TEXT, reason TEXT NOT NULL, parent_version INTEGER, created_at TEXT NOT NULL);
					INSERT INTO persons(person_id,display_name,created_at,updated_at) VALUES('p1','Gemini','2026-11-20T00:00:00Z','2026-11-20T00:00:00Z');
					INSERT INTO accounts(account_id,username,password_hash,password_salt,role,person_id,created_at,updated_at) VALUES('a1','Gemini',X'01',X'02','superadmin','p1','2026-11-20T00:00:00Z','2026-11-20T00:00:00Z');
					INSERT INTO persona_versions(body,editor_kind,editor_account_id,editor_username,reason,parent_version,created_at) VALUES('v4 body','superadmin','a1','Gemini','merge',NULL,'2026-11-20T00:00:00Z');
					""";
				cmd.ExecuteNonQuery();
			}

			var db = new Database(directory, TimeProvider.System);
			using SqlSession session = db.Open();
			JsonObject gemini = session.One("SELECT * FROM accounts WHERE username='Gemini'")!;
			Assert.Equal("root", gemini.Required("role"));
			Assert.Equal("p1", gemini.Required("person_id"));
			JsonObject v1 = session.One("SELECT * FROM persona_versions WHERE version=1")!;
			Assert.Equal("root", v1.Required("editor_kind"));
			Assert.Equal("Gemini", v1.Required("editor_username"));
		}
		finally {
			Directory.Delete(directory, true);
		}
	}
}
