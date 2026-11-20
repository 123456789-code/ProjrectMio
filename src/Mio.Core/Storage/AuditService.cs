using System.Text.Json.Nodes;

namespace Mio.Core.Storage;

/// <summary>审计日志服务，记录账号、御坂澪与系统的关键操作，并在落库前脱敏敏感字段。</summary>
public sealed class AuditService(Database db) {
	public void RecordAccount(string account_id, string username, string role, string action, string target_type, string? target_id, string summary, JsonNode? detail = null) {
		Write("account", account_id, username, role, action, target_type, target_id, summary, detail);
	}

	public void RecordMio(string action, string target_type, string? target_id, string summary, JsonNode? detail = null) {
		Write("mio", null, "御坂澪", "mio", action, target_type, target_id, summary, detail);
	}

	public void RecordSystem(string action, string target_type, string? target_id, string summary, JsonNode? detail = null) {
		Write("system", null, "system", "system", action, target_type, target_id, summary, detail);
	}

	public List<JsonObject> Query(string? actor, string? action, string? target_type, int limit) {
		using SqlSession session = db.Open();
		return session.Rows("""
			SELECT * FROM audit_logs
			WHERE ($p0 IS NULL OR actor_username=$p0)
			AND ($p1 IS NULL OR action=$p1)
			AND ($p2 IS NULL OR target_type=$p2)
			ORDER BY created_at DESC,rowid DESC LIMIT $p3
			""", actor, action, target_type, Math.Clamp(limit, 1, 200));
	}

	/// <summary>递归把 password/secret/token 等敏感字段替换成 ***。</summary>
	public static JsonNode Sanitize(JsonNode? node) {
		if (node is null) {
			return new JsonObject();
		}
		JsonNode clone = node.DeepClone();
		Scrub(clone);
		return clone;
	}

	private static void Scrub(JsonNode node) {
		if (node is JsonObject obj) {
			foreach (string key in obj.Select(pair => pair.Key).ToArray()) {
				if (key.Contains("password", StringComparison.OrdinalIgnoreCase) || key.Contains("secret", StringComparison.OrdinalIgnoreCase) || key.Contains("token", StringComparison.OrdinalIgnoreCase)) {
					obj[key] = "***";
				}
				else if (obj[key] is JsonNode child) {
					Scrub(child);
				}
			}
		}
		else if (node is JsonArray array) {
			foreach (JsonNode? item in array) {
				if (item is not null) {
					Scrub(item);
				}
			}
		}
	}

	private void Write(string actor_kind, string? actor_account_id, string actor_username, string actor_role, string action, string target_type, string? target_id, string summary, JsonNode? detail) {
		using SqlSession session = db.Open();
		session.Execute("""
			INSERT INTO audit_logs(audit_id,actor_kind,actor_account_id,actor_username,actor_role,action,target_type,target_id,summary,detail_json,created_at)
			VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9,$p10)
			""", Database.Id(), actor_kind, actor_account_id, actor_username, actor_role, action, target_type, target_id, summary, Sanitize(detail).ToJsonString(), db.Now);
	}
}
