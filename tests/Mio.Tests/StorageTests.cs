using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Security;
using Mio.Core.Storage;
using Xunit;

namespace Mio.Tests;

public sealed class StorageTests : IDisposable {
	private readonly TestClock Clock = new();
	private readonly string State = Path.Combine(AppContext.BaseDirectory, "stage1-tests", Database.Id());
	private readonly Database Db;

	public StorageTests() {
		Db = new Database(State, Clock);
	}

	public void Dispose() {
		Directory.Delete(State, true);
	}

	[Fact]
	public void SchemaWalFtsAndHistoricalPersonSurviveBindingTransfer() {
		var identities = new IdentityRepository(Db);
		JsonObject Person(string name) {
			return identities.Create(new JsonObject { ["role"] = "trusted", ["username"] = name, ["password"] = "test password" });
		}
		string first = Person("first").Required("person_id");
		string second = Person("second").Required("person_id");
		var binding = new JsonObject { ["person_id"] = first, ["channel_type"] = "sample", ["external_user_id"] = "123" };
		JsonObject original = identities.Bind(binding);
		binding["external_user_id"] = "456";
		identities.Bind(binding);
		using SqlSession session = Db.Open();
		Assert.Equal("wal", session.One("PRAGMA journal_mode")!.Required("journal_mode"));
		foreach (string table in "accounts persons channel_bindings conversations messages messages_fts deliveries attachments persona_versions memory_episodes memory_facts thought_notes poi_items reminders initiative_events turn_traces approvals auto_approval_windows usage_records kv_config".Split()) {
			Assert.Equal(1, session.Count("SELECT count(*) FROM sqlite_master WHERE type='table' AND name=$p0", table));
		}
		string conversation = "conv:person:" + first;
		var chat = new ChatRepository(Db);
		Message archived = chat.AppendInbound(conversation, "sample", "default", "123", "original speaker", "searchable archive", "platform-event");
		Assert.Equal(first, archived.SenderPersonId);
		identities.Revoke(original.Required("binding_id"));
		binding["person_id"] = second;
		binding["external_user_id"] = "123";
		identities.Bind(binding);
		Assert.Equal(first, session.One("SELECT sender_person_id FROM messages WHERE message_id=$p0", archived.MessageId)!.Required("sender_person_id"));
		Assert.Equal(1, session.Count("SELECT count(*) FROM channel_bindings WHERE person_id=$p0 AND active=0 AND revoked_at IS NOT NULL", first));
		Assert.Equal(2, session.Count("SELECT count(*) FROM channel_bindings WHERE active=1"));
		Assert.Equal(1, session.Count("SELECT count(*) FROM messages_fts WHERE messages_fts MATCH $p0", "archive"));
		session.Execute("UPDATE messages SET content_text='rewritten' WHERE message_id=$p0", archived.MessageId);
		Assert.Equal(0, session.Count("SELECT count(*) FROM messages_fts WHERE messages_fts MATCH 'archive'"));
		for (int i = 0; i < 2; i++) {
			session.Execute("INSERT INTO deliveries(delivery_id,message_id,conversation_id,channel_type,target_address,status,created_at,updated_at) VALUES($p0,$p3,$p1,'sample','123','queued',$p2,$p2)", Database.Id(), conversation, Db.Now, archived.MessageId);
		}
		Assert.Equal(2, session.Count("SELECT count(*) FROM deliveries WHERE message_id=$p0", archived.MessageId));
	}

	[Fact]
	public void QuotaUsesConfiguredLocalMidnightAndSeparatesCategories() {
		var identities = new IdentityRepository(Db);
		string guest = identities.Create(new JsonObject { ["role"] = "guest", ["username"] = "guest", ["password"] = "test password" }).Required("account_id");
		string owner = identities.Create(new JsonObject { ["role"] = "owner", ["username"] = "owner", ["password"] = "test password" }).Required("account_id");
		var config = new RuntimeConfig(Db);
		config.Patch(JsonNode.Parse("""{"quotas":{"guest_per_person_daily":1},"memory":{"daily_consolidation_cap":0}}""")!.AsObject());
		var service = new QuotaService(Db, TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai"));
		Clock.Instant = DateTimeOffset.Parse("2026-11-19T15:59:59Z");
		Assert.True(service.TryRecord("chat", guest));
		Assert.False(service.TryRecord("chat", guest));
		Assert.False(service.TryRecord("memory_consolidation"));
		Assert.True(service.TryRecord("memory_consolidation", force: true));
		Assert.True(service.TryRecord("chat", owner));
		Clock.Instant = Clock.Instant.AddSeconds(1);
		Assert.Equal("2026-11-20", service.DayKey);
		Assert.True(service.TryRecord("chat", guest));
	}
}
