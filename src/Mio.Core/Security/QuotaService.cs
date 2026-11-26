using System.Globalization;
using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Storage;

namespace Mio.Core.Security;

/// <summary>每日调用额度统计与限流服务，按角色区分个人上限、访客共享池和记忆整理每日次数。</summary>
public sealed class QuotaService(Database db, TimeZoneInfo zone) {
	public string DayKey => TimeZoneInfo.ConvertTime(db.Clock.GetUtcNow(), zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

	/// <summary>检查额度并原子记账；超限或无权限时返回 false。</summary>
	public bool TryRecord(string category, string? account_id = null, string? conversation_id = null, bool force = false, string? speaker_id = null) {
		return db.Write(session => {
			string day = DayKey;
			JsonObject config = RuntimeConfig.Read(session);
			JsonObject? person = account_id is null ? null : session.One("SELECT a.role,a.person_id,p.daily_quota_override,p.use_shared_pool FROM accounts a LEFT JOIN persons p USING(person_id) WHERE account_id=$p0 AND disabled=0", account_id) ?? throw DomainError.Forbidden();
			if (speaker_id is not null && account_id is null) {
				person = session.One("""
					SELECT coalesce(a.role,'guest') AS role,p.person_id,p.daily_quota_override,p.use_shared_pool
					FROM persons p
					LEFT JOIN accounts a ON a.person_id=p.person_id AND a.disabled=0
					WHERE p.person_id=$p0
					ORDER BY CASE a.role WHEN 'owner' THEN 0 WHEN 'trusted' THEN 1 WHEN 'guest' THEN 2 ELSE 3 END
					LIMIT 1
					""", speaker_id) ?? new JsonObject { ["role"] = "guest", ["person_id"] = speaker_id };
			}
			else if (category == "chat" && person is null) {
				person = new JsonObject { ["role"] = "guest" };
			}
			string? role = person?.Optional("role");
			string? id = person?.Optional("person_id");
			if (category == "chat" && role == "root" && id is null) {
				return false;
			}
			bool shared = category == "chat" && (role is "trusted" or "guest") && ((bool?)person?["use_shared_pool"] ?? (role == "guest"));
			if (category == "chat" && role is "guest" or "trusted" && id is not null) {
				long cap = (long?)person?["daily_quota_override"] ?? (role == "guest" ? (long)config["quotas"]!["guest_per_person_daily"]! : -1);
				if (cap >= 0 && session.Count("SELECT count(*) FROM usage_records WHERE day_key=$p0 AND person_id=$p1 AND category='chat'", day, id) >= cap) {
					return false;
				}
			}
			if (shared && session.Count("SELECT count(*) FROM usage_records WHERE day_key=$p0 AND counted_in_shared_pool=1", day) >= (long)config["quotas"]!["guest_shared_pool_daily"]!) {
				return false;
			}
			if (category == "memory_consolidation" && !force && session.Count("SELECT count(*) FROM usage_records WHERE day_key=$p0 AND category=$p1", day, category) >= (long)config["memory"]!["daily_consolidation_cap"]!) {
				return false;
			}
			session.Execute("INSERT INTO usage_records(day_key,category,person_id,conversation_id,role_at_call,counted_in_shared_pool,created_at) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)", day, category, id, conversation_id, role, shared, db.Now);
			return true;
		});
	}
}
