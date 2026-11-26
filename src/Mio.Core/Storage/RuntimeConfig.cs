using System.Globalization;
using System.Text.Json;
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
					bool dynamic_plugin = section == "plugins" && !string.IsNullOrWhiteSpace(key) && value is JsonValue pv && pv.TryGetValue<bool>(out _);
					if (!dynamic_plugin && (!known.ContainsKey(key) || !Valid(section, key, known[key], value))) {
						throw DomainError.Invalid($"配置项 {section}.{key} 的名称、类型或取值范围无效");
					}
					session.Execute("INSERT INTO kv_config(key,value_json,updated_at) VALUES($p0,$p1,$p2) ON CONFLICT(key) DO UPDATE SET value_json=excluded.value_json,updated_at=excluded.updated_at", section + "." + key, value?.ToJsonString() ?? "null", db.Now);
				}
			}
			JsonObject merged = Read(session);
			ValidateCrossFields(merged);
			return merged;
		});
	}

	private static bool Valid(string section, string key, JsonNode? expected, JsonNode? value) {
		if (expected is null) {
			return value is null || (value is JsonValue scalar_null && scalar_null.GetValueKind() == JsonValueKind.String && DateTimeOffset.TryParse(scalar_null.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _));
		}
		if (value is not JsonValue scalar) {
			return false;
		}
		if (expected.AsValue().TryGetValue<bool>(out _)) {
			return scalar.TryGetValue<bool>(out _);
		}
		if (expected.AsValue().TryGetValue<int>(out _)) {
			if (!scalar.TryGetValue<int>(out int number)) {
				return false;
			}
			return (section, key) switch {
				("initiative", "min_interval_minutes" or "max_interval_minutes") => number >= 1 && number <= 10_080,
				("initiative", "min_idle_minutes" or "unreplied_soft_limit" or "unreplied_cooldown_minutes") => number >= 0 && number <= 10_080,
				("memory", "idle_seconds") => number >= 0 && number <= 86_400,
				("memory", "batch_size") => number >= 1 && number <= 200,
				("memory", "daily_consolidation_cap") => number >= 0 && number <= 1_000,
				("chat", "debounce_ms" or "max_debounce_ms") => number >= 0 && number <= 60_000,
				("chat", "recent_window_size") => number >= 1 && number <= 200,
				("quotas", "guest_per_person_daily" or "guest_shared_pool_daily") => number >= 0 && number <= 100_000,
				("storage", "attachments_warn_mib" or "external_cache_days") => number >= 1 && number <= 1_048_576,
				_ => number >= 0
			};
		}
		if (expected.GetValueKind() == JsonValueKind.Number) {
			if (!scalar.TryGetValue<double>(out double number) || double.IsNaN(number) || double.IsInfinity(number)) {
				return false;
			}
			return section != "memory" || (number >= 0.0 && number <= 1.0);
		}
		if (expected.GetValueKind() == JsonValueKind.String) {
			if (scalar.GetValueKind() != JsonValueKind.String) {
				return false;
			}
			if (section == "initiative" && key is "active_start" or "active_end") {
				return TimeOnly.TryParseExact(scalar.ToString(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
			}
			return true;
		}
		return expected.GetValueKind() == value.GetValueKind();
	}

	private static void ValidateCrossFields(JsonObject merged) {
		JsonObject initiative = merged["initiative"]!.AsObject();
		if ((int)initiative["min_interval_minutes"]! > (int)initiative["max_interval_minutes"]!) {
			throw DomainError.Invalid("initiative.min_interval_minutes 不能大于 max_interval_minutes");
		}
		JsonObject chat = merged["chat"]!.AsObject();
		if ((int)chat["debounce_ms"]! > (int)chat["max_debounce_ms"]!) {
			throw DomainError.Invalid("chat.debounce_ms 不能大于 max_debounce_ms");
		}
		JsonObject memory = merged["memory"]!.AsObject();
		double faint = (double)memory["faint_threshold"]!;
		double hazy = (double)memory["hazy_threshold"]!;
		double vivid = (double)memory["vivid_threshold"]!;
		if (faint > hazy || hazy > vivid) {
			throw DomainError.Invalid("记忆清晰度阈值必须满足 faint_threshold <= hazy_threshold <= vivid_threshold");
		}
	}
}
