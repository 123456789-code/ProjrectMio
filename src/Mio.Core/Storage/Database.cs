using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Mio.Core.Domain;

namespace Mio.Core.Storage;

public sealed class Database {
	public event Action<Message, string>? ChannelInbound;
	internal void NotifyInbound(Message message, string instance) {
		ChannelInbound?.Invoke(message, instance);
	}

	public string DirectoryPath { get; }
	public string FilePath => Path.Combine(DirectoryPath, "mio.sqlite");
	public TimeProvider Clock { get; }
	public static JsonSerializerOptions Json { get; } = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

	public Database(string state_directory, TimeProvider clock) {
		DirectoryPath = Path.GetFullPath(state_directory);
		Clock = clock;
		Directory.CreateDirectory(DirectoryPath);
		using SqlSession session = Open();
		session.Execute("PRAGMA journal_mode=WAL");
		using Stream schema = typeof(Database).Assembly.GetManifestResourceStream("Mio.Core.Storage.Schema.sql")!;
		using var reader = new StreamReader(schema);
		session.Begin();
		session.Execute(reader.ReadToEnd());
		session.Commit();
		MigrateSchema(session);
	}

	private static void MigrateSchema(SqlSession session) {
		string accounts_sql = session.One("SELECT sql FROM sqlite_master WHERE type='table' AND name='accounts'")?.Optional("sql") ?? "";
		string persona_sql = session.One("SELECT sql FROM sqlite_master WHERE type='table' AND name='persona_versions'")?.Optional("sql") ?? "";
		bool upgrade_accounts = accounts_sql.Contains("'superadmin'", StringComparison.Ordinal) || accounts_sql.Contains("(role='root')=(person_id IS NULL)", StringComparison.Ordinal);
		bool upgrade_persona = !persona_sql.Contains("editor_account_id", StringComparison.Ordinal) || persona_sql.Contains("'superadmin'", StringComparison.Ordinal);
		if (!upgrade_accounts && !upgrade_persona) {
			return;
		}
		session.Execute("PRAGMA foreign_keys=OFF");
		try {
			session.Begin();
			if (upgrade_accounts) {
				session.Execute("""
					CREATE TABLE accounts_v3 (
						account_id TEXT PRIMARY KEY NOT NULL,
						username TEXT NOT NULL UNIQUE,
						password_hash BLOB NOT NULL,
						password_salt BLOB NOT NULL,
						role TEXT NOT NULL CHECK (role IN ('root','owner','trusted','guest')),
						person_id TEXT REFERENCES persons(person_id) CHECK (role='root' OR person_id IS NOT NULL),
						session_epoch INTEGER NOT NULL DEFAULT 1,
						disabled INTEGER NOT NULL DEFAULT 0,
						created_at TEXT NOT NULL,
						updated_at TEXT NOT NULL
					);
					INSERT INTO accounts_v3
					SELECT account_id,username,password_hash,password_salt,
						CASE WHEN role='superadmin' THEN 'root' ELSE role END,
						person_id,session_epoch,disabled,created_at,updated_at
					FROM accounts;
					DROP TABLE accounts;
					ALTER TABLE accounts_v3 RENAME TO accounts;
					""");
			}
			if (upgrade_persona) {
				bool had_editor_columns = persona_sql.Contains("editor_account_id", StringComparison.Ordinal);
				JsonObject? owner = session.One("SELECT account_id,username FROM accounts WHERE role='owner' ORDER BY created_at LIMIT 1");
				session.Execute("""
					CREATE TABLE persona_versions_v3 (
						version INTEGER PRIMARY KEY AUTOINCREMENT,
						body TEXT NOT NULL,
						editor_kind TEXT NOT NULL CHECK (editor_kind IN ('root','owner','mio','migration')),
						editor_account_id TEXT REFERENCES accounts(account_id),
						editor_username TEXT,
						reason TEXT NOT NULL,
						parent_version INTEGER,
						created_at TEXT NOT NULL
					);
					""");
				if (had_editor_columns) {
					session.Execute("""
						INSERT INTO persona_versions_v3(version,body,editor_kind,editor_account_id,editor_username,reason,parent_version,created_at)
						SELECT version,body,
							CASE WHEN editor_kind='superadmin' THEN 'root' ELSE editor_kind END,
							editor_account_id,editor_username,reason,parent_version,created_at
						FROM persona_versions;
						""");
				}
				else {
					session.Execute("""
						INSERT INTO persona_versions_v3(version,body,editor_kind,editor_account_id,editor_username,reason,parent_version,created_at)
						SELECT version,body,editor_kind,
							CASE WHEN editor_kind='owner' THEN $p0 ELSE NULL END,
							CASE WHEN editor_kind='owner' THEN $p1 WHEN editor_kind='mio' THEN '御坂澪' ELSE editor_kind END,
							reason,parent_version,created_at
						FROM persona_versions;
						""", owner?.Optional("account_id"), owner?.Optional("username") ?? "owner");
				}
				session.Execute("DROP TABLE persona_versions; ALTER TABLE persona_versions_v3 RENAME TO persona_versions;");
			}
			session.Execute("UPDATE audit_logs SET actor_role='root' WHERE actor_role='superadmin'");
			session.Execute("PRAGMA user_version=3");
			session.Commit();
		}
		finally {
			session.Execute("PRAGMA foreign_keys=ON");
		}
		if (session.Rows("PRAGMA foreign_key_check").Count > 0) {
			throw new InvalidOperationException("数据库结构升级后外键校验失败");
		}
	}

	public SqlSession Open() {
		return new SqlSession(new SqliteConnectionStringBuilder { DataSource = FilePath, ForeignKeys = true, Pooling = false }.ToString());
	}

	public T Write<T>(Func<SqlSession, T> action) {
		using SqlSession session = Open();
		session.Begin();
		T result = action(session);
		session.Commit();
		return result;
	}

	public string Now => Format(Clock.GetUtcNow());

	public static string Format(DateTimeOffset instant) {
		return instant.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
	}

	public static string Id() {
		return Guid.NewGuid().ToString();
	}
}

public sealed class SqlSession : IDisposable {
	private readonly SqliteConnection Connection;
	private SqliteTransaction? Transaction;

	internal SqlSession(string connection_string) {
		Connection = new(connection_string);
		Connection.Open();
		Execute("PRAGMA busy_timeout=5000");
	}

	internal void Begin() {
		Transaction = Connection.BeginTransaction();
	}

	internal void Commit() {
		Transaction!.Commit();
		Transaction.Dispose();
		Transaction = null;
	}

	private SqliteCommand Command(string sql, object?[] values) {
		SqliteCommand command = Connection.CreateCommand();
		command.Transaction = Transaction;
		command.CommandText = sql;
		for (int i = 0; i < values.Length; i++) {
			object? value = values[i];
			command.Parameters.AddWithValue("$p" + i, value is JsonValue scalar ? Scalar(scalar) : value is JsonNode node ? node.ToJsonString() : value ?? DBNull.Value);
		}
		return command;
	}

	private static object Scalar(JsonValue value) {
		return value.GetValueKind() switch {
			JsonValueKind.String => value.ToString(),
			JsonValueKind.True => 1,
			JsonValueKind.False => 0,
			_ => value.ToJsonString()
		};
	}

	public int Execute(string sql, params object?[] values) {
		using SqliteCommand command = Command(sql, values);
		return command.ExecuteNonQuery();
	}

	public List<JsonObject> Rows(string sql, params object?[] values) {
		using SqliteCommand command = Command(sql, values);
		using SqliteDataReader reader = command.ExecuteReader();
		var rows = new List<JsonObject>();
		while (reader.Read()) {
			var row = new JsonObject();
			for (int i = 0; i < reader.FieldCount; i++) {
				string name = reader.GetName(i);
				bool json = name.EndsWith("_json", StringComparison.Ordinal);
				JsonNode? value = reader.IsDBNull(i) ? null : json ? JsonNode.Parse(reader.GetString(i)) :
					name is "use_shared_pool" or "disabled" or "verified" or "active" or "consolidated" or "pinned" or "counted_in_shared_pool" or "can_send" or "blob_available" ? JsonValue.Create(reader.GetBoolean(i)) : JsonSerializer.SerializeToNode(reader.GetValue(i));
				row[json ? name[..^5] : name] = value;
			}
			rows.Add(row);
		}
		return rows;
	}

	public JsonObject? One(string sql, params object?[] values) {
		return Rows(sql, values).FirstOrDefault();
	}

	public long Count(string sql, params object?[] values) {
		using SqliteCommand command = Command(sql, values);
		return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
	}

	public void Dispose() {
		Transaction?.Dispose();
		Connection.Dispose();
	}
}

// Table and column identifiers come exclusively from the domain model.
public sealed class Repository<T> where T : class {
	private static readonly (string Table, string Key) Mapping = typeof(T).Name switch {
		nameof(Person) => ("persons", "person_id"),
		nameof(Account) => ("accounts", "account_id"),
		nameof(ChannelBinding) => ("channel_bindings", "binding_id"),
		nameof(Conversation) => ("conversations", "conversation_id"),
		nameof(Message) => ("messages", "message_id"),
		nameof(Delivery) => ("deliveries", "delivery_id"),
		nameof(Attachment) => ("attachments", "attachment_id"),
		nameof(PersonaVersion) => ("persona_versions", "version"),
		nameof(MemoryEpisode) => ("memory_episodes", "episode_id"),
		nameof(MemoryFact) => ("memory_facts", "fact_id"),
		nameof(ThoughtNote) => ("thought_notes", "note_id"),
		nameof(PoiItem) => ("poi_items", "poi_id"),
		nameof(Reminder) => ("reminders", "reminder_id"),
		nameof(InitiativeEvent) => ("initiative_events", "event_id"),
		nameof(TurnTrace) => ("turn_traces", "trace_id"),
		nameof(AutoApprovalWindow) => ("auto_approval_windows", "window_id"),
		nameof(Approval) => ("approvals", "approval_id"),
		nameof(UsageRecord) => ("usage_records", "record_id"),
		nameof(ConfigEntry) => ("kv_config", "key"),
		_ => throw new NotSupportedException(typeof(T).Name)
	};

	public T? Get(SqlSession session, object key) {
		return session.One($"SELECT * FROM {Mapping.Table} WHERE {Mapping.Key}=$p0", key)?.Deserialize<T>(Database.Json);
	}

	public void Insert(SqlSession session, T entity) {
		JsonObject row = JsonSerializer.SerializeToNode(entity, Database.Json)!.AsObject();
		if (Mapping.Key is "version" or "record_id" && (long?)row[Mapping.Key] == 0) {
			row.Remove(Mapping.Key);
		}
		string[] columns = [.. row.Select(pair => Column(pair.Key))];
		object?[] values = [.. row.Select(pair => Value(pair.Key, pair.Value))];
		string parameters = string.Join(',', Enumerable.Range(0, values.Length).Select(index => "$p" + index));
		session.Execute($"INSERT INTO {Mapping.Table} ({string.Join(',', columns)}) VALUES ({parameters})", values);
	}

	private static string Column(string key) {
		return key is "sync_proactive_channels" or "quota_policy" or "attachments" or "participant_person_ids" or "source_message_ids" or "delivery_ids" or "model_input" or "injected_memories" or "mounted_tools" or "tool_calls" or "output_messages" or "arguments" or "value" ? key + "_json" : key;
	}

	private static object? Value(string key, JsonNode? value) {
		if (key == "value" && value is null) {
			return "null";
		}
		if (key is "password_hash" or "password_salt") {
			return value?.Deserialize<byte[]>();
		}
		return Column(key) == key ? value : value?.ToJsonString();
	}
}
