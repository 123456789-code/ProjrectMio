using System.Text.Json.Nodes;
using Mio.Core.Domain;

namespace Mio.Core.Storage;

/// <summary>可热更新的运行时配置读取与校验（存放在 kv_config 表中，未覆盖项回落到默认值）。</summary>
public sealed class RuntimeConfig(Database db) {
	private const string DEFAULTS = """
		{
			"initiative":{"enabled":true,"active_start":"09:00","active_end":"23:30","min_interval_minutes":45,"max_interval_minutes":120,"min_idle_minutes":10,"unreplied_soft_limit":2,"unreplied_cooldown_minutes":240,"quiet_until":null},
			"memory":{"consolidation_enabled":true,"idle_seconds":300,"batch_size":12,"daily_consolidation_cap":20,"vivid_threshold":0.65,"hazy_threshold":0.30,"faint_threshold":0.10},
			"chat":{"debounce_ms":1200,"max_debounce_ms":4000,"recent_window_size":16},
			"quotas":{"guest_per_person_daily":20,"guest_shared_pool_daily":50},
			"storage":{"attachments_warn_mib":2048,"external_cache_days":30},
			"plugins":{"web_search":true,"python_exec":true,"documents":true,"shell_exec":true}
		}
		""";

	public JsonObject Read() {
		using SqlSession session = db.Open();
		return Read(session);
	}

	public static JsonObject Read(SqlSession session) {
		var result = JsonNode.Parse(DEFAULTS)!.AsObject();
		foreach (JsonObject row in session.Rows("SELECT * FROM kv_config WHERE instr(key,'.')>0 AND instr(key,':')=0")) {
			string[] parts = row.Required("key").Split('.', 2);
			if (parts.Length == 2 && result[parts[0]] is JsonObject section) {
				section[parts[1]] = row["value"]?.DeepClone();
			}
		}
		return result;
	}

	/// <summary>校验分组名、键名与值类型后，批量热更新运行时配置。</summary>
	public JsonObject Patch(JsonObject patch) {
		return db.Write(session => {
			JsonObject defaults = JsonNode.Parse(DEFAULTS)!.AsObject();
			foreach ((string section, JsonNode? fields) in patch) {
				if (defaults[section] is not JsonObject known || fields is not JsonObject changes) {
					throw DomainError.Invalid("未知配置分组");
				}
				foreach ((string key, JsonNode? value) in changes) {
					if (!known.ContainsKey(key) || !Valid(known[key], value)) {
						throw DomainError.Invalid($"配置项 {section}.{key} 的名称或类型无效");
					}
					session.Execute("INSERT INTO kv_config VALUES($p0,$p1,$p2) ON CONFLICT(key) DO UPDATE SET value_json=excluded.value_json,updated_at=excluded.updated_at", section + "." + key, value?.ToJsonString() ?? "null", db.Now);
				}
			}
			return Read(session);
		});
	}

	private static bool Valid(JsonNode? expected, JsonNode? value) {
		if (expected is null) {
			return value is null || DateTimeOffset.TryParse(value.ToString(), out _);
		}
		if (value is not JsonValue scalar) {
			return false;
		}
		if (expected.AsValue().TryGetValue<bool>(out _)) {
			return scalar.TryGetValue<bool>(out _);
		}
		if (expected.AsValue().TryGetValue<int>(out _)) {
			return scalar.TryGetValue<int>(out _);
		}
		return expected.GetValueKind() == value.GetValueKind();
	}
}
