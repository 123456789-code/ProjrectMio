using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Mio.Core.Domain;

namespace Mio.Core.Storage;

/// <summary>SQLite 单库管理器（WAL 模式），负责初始化建表与事务封装。</summary>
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
		long current_version = session.Count("PRAGMA user_version");
		using Stream schema = typeof(Database).Assembly.GetManifestResourceStream("Mio.Core.Storage.Schema.sql")!;
		using var reader = new StreamReader(schema);
		session.Begin(immediate: true);
		session.Execute(reader.ReadToEnd());
		if (current_version > 0 && current_version < 3) {
			MigrateFromVersion(session, current_version);
		}
		session.Commit();
	}

	private static void MigrateFromVersion(SqlSession session, long from_version) {
		if (from_version < 3) {
			HashSet<string> persona_columns = session.Rows("PRAGMA table_info(persona_versions)")
				.Select(row => row.Required("name"))
				.ToHashSet(StringComparer.OrdinalIgnoreCase);
			if (!persona_columns.Contains("editor_account_id")) {
				session.Execute("ALTER TABLE persona_versions ADD COLUMN editor_account_id TEXT REFERENCES accounts(account_id)");
			}
			if (!persona_columns.Contains("editor_username")) {
				session.Execute("ALTER TABLE persona_versions ADD COLUMN editor_username TEXT");
			}
		}
	}

	public SqlSession Open() {
		return new SqlSession(new SqliteConnectionStringBuilder { DataSource = FilePath, ForeignKeys = true, Pooling = false }.ToString());
	}

	/// <summary>在单个写事务中执行回调并自动提交。</summary>
	public T Write<T>(Func<SqlSession, T> action) {
		using SqlSession session = Open();
		session.Begin(immediate: true);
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

/// <summary>轻量 SQLite 会话包装，统一参数绑定并把 *_json 列自动还原为 JsonNode。</summary>
public sealed class SqlSession : IDisposable {
	private readonly SqliteConnection Connection;
	private SqliteTransaction? Transaction;

	internal SqlSession(string connection_string) {
		Connection = new(connection_string);
		Connection.Open();
		Execute("PRAGMA busy_timeout=5000");
	}

	internal void Begin(bool immediate = false) {
		Transaction = Connection.BeginTransaction(System.Data.IsolationLevel.Unspecified, deferred: !immediate);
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
			JsonValueKind.Null => DBNull.Value,
			JsonValueKind.Number => value.TryGetValue(out long integer) ? integer : value.TryGetValue(out double floating) ? floating : value.ToJsonString(),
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
					name is "use_shared_pool" or "disabled" or "verified" or "active" or "consolidated" or "pinned" or "counted_in_shared_pool" or "can_send" or "blob_available" or "has_unsent_text" ? JsonValue.Create(reader.GetBoolean(i)) : JsonSerializer.SerializeToNode(reader.GetValue(i));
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
