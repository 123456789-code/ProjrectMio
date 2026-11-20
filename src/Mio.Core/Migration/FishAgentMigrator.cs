using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Mio.Core.Domain;
using Mio.Core.Storage;

namespace Mio.Core.Migration;

public sealed class MigrationCount {
	public int Imported { get; private set; }
	public int Skipped { get; private set; }

	internal void Record(bool imported) {
		if (imported) {
			Imported++;
		}
		else {
			Skipped++;
		}
	}
}

public sealed class MigrationReport {
	public MigrationCount Persona { get; } = new();
	public MigrationCount Facts { get; } = new();
	public MigrationCount Messages { get; } = new();
	public MigrationCount Accounts { get; } = new();
	public MigrationCount Bindings { get; } = new();
	public MigrationCount Groups { get; } = new();
	public MigrationCount ReferenceImage { get; } = new();
}

public sealed class FishAgentMigrator(Database db) {
	public static void CheckDestination(string source, string state) {
		string relative = Path.GetRelativePath(source, state);
		if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) {
			throw new IOException("目标状态目录位于源目录内");
		}
	}

	public MigrationReport Import(string source) {
		CheckDestination(source, db.DirectoryPath);
		var report = new MigrationReport();
		string memory = Path.Combine(source, "memory-service");
		db.Write(target => {
			string accounts = Path.Combine(source, "web-accounts.json");
			if (File.Exists(accounts)) {
				Accounts(target, JsonNode.Parse(File.ReadAllText(accounts))!.AsObject(), report);
			}
			ReadSource(Path.Combine(memory, "memory.sqlite"), records => Memories(target, records, report));
			ReadSource(Path.Combine(source, "messages.sqlite"), messages => Messages(target, messages, report));
			return true;
		});
		string image = Path.Combine(memory, "persona-reference.png");
		if (File.Exists(image)) {
			string path = Path.Combine(db.DirectoryPath, "persona-reference.png");
			bool copy = !File.Exists(path);
			if (copy) {
				string temporary = Path.Combine(db.DirectoryPath, Path.GetRandomFileName());
				try {
					File.Copy(image, temporary);
					File.Move(temporary, path);
				}
				finally {
					File.Delete(temporary);
				}
			}
			report.ReferenceImage.Record(copy);
		}
		return report;
	}

	private void ReadSource(string path, Action<SqlSession> read) {
		string? snapshot = null;
		try {
			string location = new Uri(Path.GetFullPath(path)).AbsoluteUri + "?immutable=1";
			if (File.Exists(path + "-wal")) {
				// Read committed WAL frames without creating or updating the source's shared-memory index.
				snapshot = Directory.CreateDirectory(Path.Combine(db.DirectoryPath, Database.Id())).FullName;
				location = Path.Combine(snapshot, Path.GetFileName(path));
				File.Copy(path, location);
				File.Copy(path + "-wal", location + "-wal");
			}
			using var session = new SqlSession(new SqliteConnectionStringBuilder { DataSource = location, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
			session.Execute("PRAGMA temp_store=MEMORY");
			read(session);
		}
		finally {
			if (snapshot is not null) {
				Directory.Delete(snapshot, true);
			}
		}
	}

	private static string Timestamp(JsonNode stamp) {
		string value = stamp.ToString();
		if (long.TryParse(value, out long number)) {
			return Database.Format(number > 99999999999 ? DateTimeOffset.FromUnixTimeMilliseconds(number) : DateTimeOffset.FromUnixTimeSeconds(number));
		}
		return Database.Format(DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal));
	}

	private void Memories(SqlSession target, SqlSession source, MigrationReport report) {
		foreach (JsonObject row in source.Rows("SELECT r.rev,r.body,r.saved,p.reason FROM records r LEFT JOIN persona_reasons p ON p.rev=r.rev WHERE r.id='persona' ORDER BY r.rev")) {
			string key = "fish-mig:persona:" + row["rev"];
			bool fresh = target.Execute("INSERT INTO kv_config VALUES($p0,'true',$p1) ON CONFLICT(key) DO NOTHING", key, db.Now) == 1;
			if (fresh) {
				target.Execute("INSERT INTO persona_versions(body,editor_kind,reason,parent_version,created_at) SELECT $p0,'migration',$p1,max(version),$p2 FROM persona_versions", row["body"], row["reason"]?.ToString() ?? "", Timestamp(row["saved"]!));
			}
			report.Persona.Record(fresh);
		}
		foreach (JsonObject row in source.Rows("SELECT * FROM (SELECT *,row_number() OVER(PARTITION BY id ORDER BY rev DESC) AS position FROM records WHERE id!='persona') WHERE position=1")) {
			string saved = Timestamp(row["saved"]!);
			int changed = target.Execute("""
				INSERT INTO memory_facts(fact_id,audience_scope,category,subject,body,state,version,valid_from,valid_until,created_at,updated_at)
				VALUES($p0,'scope:owner',$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p8)
				ON CONFLICT(fact_id) DO UPDATE SET category=excluded.category,subject=excluded.subject,body=excluded.body,state=excluded.state,
				version=excluded.version,valid_from=excluded.valid_from,valid_until=excluded.valid_until,updated_at=excluded.updated_at WHERE excluded.version>memory_facts.version
				""", "fish-mig:" + row["id"], row["kind"]?.ToString() is "preference" or "commitment" or "correction" or "relationship" ? row["kind"] : "fact", row["subject"]?.ToString() ?? "", row["body"], row["state"]?.ToString() == "active" ? "active" : "disabled", row["rev"], row["from_at"] is JsonNode start ? Timestamp(start) : saved, row["end_at"] is JsonNode end && end.ToString() != "0" ? Timestamp(end) : null, saved);
			report.Facts.Record(changed != 0);
		}
	}

	private void Accounts(SqlSession target, JsonObject accounts, MigrationReport report) {
		var identities = new IdentityRepository(db);
		foreach ((string username, JsonNode? value) in accounts) {
			JsonObject entry = value!.AsObject();
			JsonObject? existing = target.One("SELECT person_id FROM accounts WHERE username=$p0", username);
			string? person = existing?["person_id"]?.ToString();
			if (existing is null) {
				int level = (int)entry["Level"]!;
				string role = username == "root" ? "root" : level == 1 && target.Count("SELECT count(*) FROM accounts WHERE role='owner'") == 0 ? "owner" : level <= 3 ? "trusted" : "guest";
				person = role == "root" ? null : identities.CreatePerson(target, username, null);
				target.Execute("INSERT INTO accounts(account_id,username,password_hash,password_salt,role,person_id,created_at,updated_at) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p6)", Database.Id(), username, Convert.FromBase64String(entry.Required("Hash")), Convert.FromBase64String(entry.Required("Salt")), role, person, db.Now);
				identities.EnsureConversation(target, role, person);
			}
			report.Accounts.Record(existing is null);
			// The legacy account format names its external identity field after the channel.
			foreach ((string field, JsonNode? address) in entry.Where(pair => pair.Key is not ("Level" or "Salt" or "Hash" or "Group"))) {
				string channel = field.ToLowerInvariant();
				if (person is not null && address is not null) {
					string key = $"fish-mig:{channel}:{username}:{address}";
					report.Bindings.Record(target.Execute("INSERT INTO channel_bindings(binding_id,person_id,channel_type,channel_instance_id,external_user_id,created_at) VALUES($p0,$p1,$p2,$p3,$p4,$p5) ON CONFLICT DO NOTHING", key, person, channel, channel + "-main", address.ToString(), db.Now) == 1);
				}
				if (entry["Group"] is JsonNode group) {
					string suffix = $"group:{channel}:{group}";
					report.Groups.Record(target.Execute("INSERT INTO conversations(conversation_id,kind,isolation_scope_id,title,channel_type,external_conversation_id,group_manager_person_id,created_at,updated_at) VALUES($p0,'group',$p1,$p2,$p3,$p4,$p5,$p6,$p6) ON CONFLICT(conversation_id) DO NOTHING", "conv:" + suffix, "scope:" + suffix, group.ToString(), channel, "group:" + group, person, db.Now) == 1);
				}
			}
		}
	}

	private void Messages(SqlSession target, SqlSession source, MigrationReport report) {
		JsonObject? owner = target.One("SELECT person_id,username FROM accounts WHERE role='owner' LIMIT 1");
		bool has_work_events = source.Count("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='work_events'") > 0;
		foreach (JsonObject row in source.Rows("SELECT id,arrived,local,record FROM messages ORDER BY arrived,rowid")) {
			JsonNode? record = JsonNode.Parse(row.Required("record"));
			JsonNode? evt = record?["Event"];
			string conversation = evt?["Source"]?["Conversation"]?.ToString() ?? "";
			string module = evt?["Source"]?["Module"]?.ToString() ?? "";
			bool local = row["local"]?.ToString() == "1" || module is "local" or "local-chat";
			string external = conversation.StartsWith("private:", StringComparison.OrdinalIgnoreCase) ? conversation[8..] : conversation;
			bool bound = target.Count("SELECT count(*) FROM channel_bindings WHERE person_id=$p0 AND external_user_id=$p1 AND active=1", owner?["person_id"], external) > 0;
			string text = evt?["Payload"]?["message"] is JsonArray parts ? string.Concat(parts.Where(part => part?["type"]?.ToString() == "text").Select(part => part?["data"]?["text"]?.ToString())) : "";
			if (conversation.StartsWith("group:", StringComparison.OrdinalIgnoreCase) || !(local || bound || conversation is "owner" or "conv:owner" or "local") || text.Length == 0) {
				report.Messages.Record(false);
				continue;
			}
			string stamp = Timestamp(evt?["Time"] ?? row["arrived"]!);
			target.Execute("INSERT INTO conversations(conversation_id,kind,isolation_scope_id,title,channel_type,owner_person_id,created_at,updated_at) VALUES('conv:owner','owner_unified','scope:owner','御坂澪','unified',$p0,$p1,$p1) ON CONFLICT(conversation_id) DO NOTHING", owner?["person_id"], stamp);
			string event_id = "fish-mig:" + row["id"];
			bool added = Message(target, event_id, text, "person", owner?["person_id"], owner?["username"]?.ToString() ?? "owner", stamp);
			bool replied = false;
			if (has_work_events) {
				string work_id = row.Required("id").EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? row.Required("id")[..^5] : row.Required("id");
				foreach (JsonObject sent in source.Rows("SELECT seq,text,time FROM work_events WHERE work=$p0 AND kind='reply' AND phase='sent' ORDER BY seq", work_id)) {
					string reply_body = sent.Optional("text") ?? "";
					if (reply_body.Length > 0) {
						Message(target, $"fish-work:{work_id}:{sent["seq"]}", reply_body, "mio", null, "御坂澪", sent["time"] is JsonNode t ? Timestamp(t) : stamp);
						replied = true;
					}
				}
			}
			if (!replied && record?["Result"]?["Reply"] is JsonValue reply && reply.TryGetValue(out string? body) && body.Length > 0) {
				Message(target, "fish-reply:" + row["id"], body, "mio", null, "御坂澪", stamp);
			}
			report.Messages.Record(added);
			if (added) {
				target.Execute("UPDATE conversations SET last_message_at=max(coalesce(last_message_at,$p0),$p0), updated_at=max(updated_at,$p0) WHERE conversation_id='conv:owner'", stamp);
			}
		}
	}

	private static bool Message(SqlSession session, string id, string body, string kind, JsonNode? person, string display, string stamp) {
		return session.Execute("INSERT INTO messages(message_id,conversation_id,isolation_scope_id,platform_event_id,sender_kind,sender_person_id,sender_display_name,source_channel,content_text,created_at) VALUES($p0,'conv:owner','scope:owner',$p1,$p2,$p3,$p4,'fish',$p5,$p6) ON CONFLICT DO NOTHING", Database.Id(), id, kind, person, display, body, stamp) == 1;
	}
}
