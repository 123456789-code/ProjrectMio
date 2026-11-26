using System.Text.Json.Nodes;
using Mio.Core.Domain;

namespace Mio.Core.Storage;

/// <summary>记忆事实（L3）持久化仓储，供工具层与后台整理器共同依赖，消除核心层对工具层的反向依赖。</summary>
public static class MemoryRepository {
	public static JsonObject CommitFact(Database db, SqlSession session, string scope, JsonObject args, string? subject_person_id = null) {
		string action = args.Required("action");
		string id = args.Optional("fact_id") ?? Database.Id();
		JsonObject? previous = session.One("SELECT * FROM memory_facts WHERE fact_id=$p0 AND audience_scope=$p1", id, scope);
		if (action is "disable" or "supersede") {
			JsonObject old = session.One("UPDATE memory_facts SET state=$p2,updated_at=$p3 WHERE fact_id=$p0 AND audience_scope=$p1 AND state='active' RETURNING *", id, scope, action == "disable" ? "disabled" : "superseded", db.Now) ?? throw DomainError.Missing();
			if (action == "disable") {
				return old;
			}
			id = Database.Id();
		}
		else if (action != "upsert") {
			throw DomainError.Invalid("未知事实操作");
		}
		string? resolved_person = subject_person_id ?? previous?.Optional("subject_person_id");
		return session.One("""
			INSERT INTO memory_facts(fact_id,audience_scope,subject_person_id,category,subject,body,state,valid_from,valid_until,created_at,updated_at,version,supersedes_fact_id)
			VALUES($p0,$p1,$p9,$p2,$p3,$p4,'active',$p5,$p6,$p5,$p5,$p7,$p8)
			ON CONFLICT(fact_id) DO UPDATE SET subject_person_id=coalesce(excluded.subject_person_id,memory_facts.subject_person_id),category=excluded.category,subject=excluded.subject,body=excluded.body,valid_until=excluded.valid_until,updated_at=excluded.updated_at,version=memory_facts.version+1
			WHERE memory_facts.audience_scope=excluded.audience_scope AND memory_facts.state='active' RETURNING *
			""", id, scope, args.Optional("category") ?? previous?.Optional("category") ?? "fact", args.Optional("subject") ?? previous?.Required("subject") ?? throw DomainError.Invalid("缺少 subject"), args.Required("body"), db.Now, args.Optional("valid_until"), (int?)previous?["version"] + 1 ?? 1, action == "supersede" ? previous!["fact_id"] : null, resolved_person) ?? throw DomainError.Conflict("事实不可编辑");
	}
}
