using System.Globalization;
using System.Text.Json.Nodes;
using Mio.Core;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Plugins;
using Mio.Core.Storage;

namespace Mio.Host;

internal static class Observatory {
	public static void Map(RouteGroupBuilder admin, RouteGroupBuilder owner) {
		admin.MapGet("/traces", (Database db, string? conversation_id, string? before, int? limit) => {
			using SqlSession session = db.Open();
			int size = Math.Max(1, limit ?? 30);
			List<JsonObject> rows = session.Rows("""
				SELECT trace_id,conversation_id,trigger_kind,started_at,completed_at,engine_name,stop_reason,error_message,
				json_array_length(tool_calls_json) AS tool_call_count,json_array_length(injected_memories_json) AS injected_memory_count
				FROM turn_traces WHERE ($p0 IS NULL OR conversation_id=$p0) AND
				($p1 IS NULL OR (started_at,rowid)<(SELECT started_at,rowid FROM turn_traces WHERE trace_id=$p1))
				ORDER BY started_at DESC,rowid DESC LIMIT $p2
				""", conversation_id, before, (long)size + 1);
			bool more = rows.Count > size;
			if (more) {
				rows.RemoveAt(size);
			}
			return new { Items = rows, NextCursor = more ? rows[^1]["trace_id"] : null, HasMore = more };
		});
		admin.MapGet("/traces/{trace_id}", (string trace_id, Database db) => {
			using SqlSession session = db.Open();
			return session.One("SELECT * FROM turn_traces WHERE trace_id=$p0", trace_id) ?? throw DomainError.Missing();
		});
		admin.MapGet("/tools", (PluginHost plugins) => new { Items = plugins.Tools() });
		admin.MapGet("/memory/episodes", (Database db, string? scope, bool? include_disabled, string? q, int? limit) => {
			using SqlSession session = db.Open();
			List<JsonObject> rows = session.Rows("SELECT * FROM memory_episodes WHERE ($p0 IS NULL OR audience_scope=$p0) AND (disabled=0 OR $p1) AND ($p2 IS NULL OR instr(title||' '||vivid_text||' '||hazy_text||' '||faint_text||' '||keywords,$p2)>0) ORDER BY occurred_at DESC LIMIT $p3", scope, include_disabled ?? false, q, limit ?? 50);
			JsonNode config = RuntimeConfig.Read(session)["memory"]!;
			return new { Items = rows.Select(row => Episode(row, db.Clock, config)).ToArray() };
		});
		admin.MapPatch("/memory/episodes/{episode_id}", async (HttpContext ctx, string episode_id, JsonObject body, Database db, RuntimeConfig config, IAgentEngine engine, AuditService audit) => {
			JsonObject row = ManagementApi.Patch(db, "memory_episodes", "episode_id", episode_id, body, "pinned", "disabled", "vivid_text", "hazy_text", "faint_text", "importance");
			if (body.Flag("disabled") == true) {
				await engine.RotateScopeAsync(row.Required("audience_scope"), CancellationToken.None);
			}
			audit.RecordAccount(ctx.AccountId(), ctx.Username(db), ctx.Role(), "memory.episode.patch", "episode", episode_id, $"修改情景记忆：{row.Optional("title")}", body);
			return Episode(row, db.Clock, config.Read()["memory"]!);
		});
		admin.MapPost("/memory/consolidate-now", async (HttpContext ctx, JsonObject? body, Database db, IEngineControl engine, AuditService audit, CancellationToken token) => {
			bool force = body?.Flag("force") ?? false;
			ConsolidationResult result = await engine.ConsolidateAsync(force, token);
			audit.RecordAccount(ctx.AccountId(), ctx.Username(db), ctx.Role(), "memory.consolidate", "memory", null, $"手动触发记忆整理（force={force}，处理 {result.ProcessedMessages} 条）", new JsonObject { ["force"] = force, ["triggered"] = result.Triggered, ["processed_messages"] = result.ProcessedMessages });
			return result;
		});
		admin.MapGet("/memory/facts", (Database db, string? scope, bool? include_inactive) => {
			using SqlSession session = db.Open();
			return new { Items = session.Rows("SELECT * FROM memory_facts WHERE ($p0 IS NULL OR audience_scope=$p0) AND (state='active' OR $p1) ORDER BY updated_at DESC", scope, include_inactive ?? false) };
		});
		admin.MapPatch("/memory/facts/{fact_id}", async (HttpContext ctx, string fact_id, JsonObject body, Database db, IAgentEngine engine, AuditService audit) => {
			if (body.Optional("state") is not (null or "active" or "disabled")) {
				throw DomainError.Invalid("事实状态无效");
			}
			JsonObject row = ManagementApi.Patch(db, "memory_facts", "fact_id", fact_id, body, "body", "state");
			if (body.Optional("state") == "disabled") {
				await engine.RotateScopeAsync(row.Required("audience_scope"), CancellationToken.None);
			}
			audit.RecordAccount(ctx.AccountId(), ctx.Username(db), ctx.Role(), "memory.fact.patch", "fact", fact_id, $"修改精确事实：{row.Optional("subject")}", body);
			return row;
		});
		admin.MapGet("/persona", (Database db, MioConfiguration config) => {
			using SqlSession session = db.Open();
			JsonObject? latest = session.One("SELECT * FROM persona_versions ORDER BY version DESC LIMIT 1");
			string? image_path = ImagePath(db, config);
			bool image = image_path is not null;
			return new { CurrentVersion = (long?)latest?["version"] ?? 0, Body = (string?)latest?["body"] ?? "", EditorKind = latest?["editor_kind"], EditorAccountId = latest?["editor_account_id"], EditorUsername = latest?["editor_username"], Reason = latest?["reason"], UpdatedAt = latest?["created_at"], HasReferenceImage = image, ReferenceImageUrl = image ? "/api/persona/reference-image" : null };
		});
		admin.MapGet("/persona/versions", (Database db) => {
			using SqlSession session = db.Open();
			return new { Items = session.Rows("SELECT * FROM persona_versions ORDER BY version DESC") };
		});
		owner.MapPut("/persona", (HttpContext ctx, Database db, AuditService audit, JsonObject body) => SavePersona(ctx, db, audit, body, false));
		owner.MapPost("/persona/rollback", (HttpContext ctx, Database db, AuditService audit, JsonObject body) => SavePersona(ctx, db, audit, body, true));
		admin.MapGet("/persona/reference-image", (HttpContext ctx, Database db, MioConfiguration config) => {
			string? path = ImagePath(db, config);
			if (path is null) {
				throw DomainError.Missing();
			}
			ctx.Response.Headers.CacheControl = "no-cache";
			string mime = Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
			return Results.File(path, mime);
		});
		admin.MapGet("/initiative/poi", (Database db, bool? include_archived) => {
			using SqlSession session = db.Open();
			return new { Items = session.Rows("SELECT * FROM poi_items WHERE status!='archived' OR $p0 ORDER BY priority DESC,last_touched_at DESC", include_archived ?? false) };
		});
		admin.MapPost("/initiative/poi", (HttpContext ctx, Database db, AuditService audit, JsonObject body) => {
			using SqlSession session = db.Open();
			JsonObject item = session.One("INSERT INTO poi_items VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p6,$p6) RETURNING *", Database.Id(), body.Required("title"), body.Optional("description") ?? "", body.Optional("status") ?? "active", body.Number("priority") ?? 50, body.Optional("notes") ?? "", db.Now)!;
			audit.RecordAccount(ctx.AccountId(), ctx.Username(db), ctx.Role(), "poi.create", "poi", item.Optional("poi_id"), $"新增兴趣点：{item.Optional("title")}", body);
			return Results.Json(item, statusCode: 201);
		});
		admin.MapPatch("/initiative/poi/{poi_id}", (HttpContext ctx, string poi_id, JsonObject body, Database db, AuditService audit) => {
			JsonObject patch = body.DeepClone().AsObject();
			body["last_touched_at"] = db.Now;
			JsonObject updated = ManagementApi.Patch(db, "poi_items", "poi_id", poi_id, body, "title", "description", "status", "priority", "notes", "last_touched_at");
			audit.RecordAccount(ctx.AccountId(), ctx.Username(db), ctx.Role(), "poi.patch", "poi", poi_id, $"更新兴趣点：{updated.Optional("title")}", patch);
			return updated;
		});
		admin.MapDelete("/initiative/poi/{poi_id}", (HttpContext ctx, string poi_id, Database db, AuditService audit) => {
			using SqlSession session = db.Open();
			JsonObject? removed = session.One("DELETE FROM poi_items WHERE poi_id=$p0 RETURNING title", poi_id);
			if (removed is null) {
				throw DomainError.Missing();
			}
			audit.RecordAccount(ctx.AccountId(), ctx.Username(db), ctx.Role(), "poi.delete", "poi", poi_id, $"删除兴趣点：{removed.Optional("title")}");
			return Results.NoContent();
		});
		admin.MapGet("/initiative/events", (Database db, int? limit) => {
			using SqlSession session = db.Open();
			return new { Items = session.Rows("SELECT * FROM initiative_events ORDER BY triggered_at DESC LIMIT $p0", limit ?? 50) };
		});
		owner.MapPost("/initiative/trigger-now", async (HttpContext ctx, Database db, IEngineControl engine, AuditService audit, CancellationToken token) => {
			InitiativeResult result = await engine.TriggerAsync(token);
			audit.RecordAccount(ctx.AccountId(), ctx.Username(db), ctx.Role(), "initiative.trigger", "initiative", result.EventId, "手动触发一次自主思考", new JsonObject { ["event_id"] = result.EventId, ["trace_id"] = result.TraceId });
			return result;
		});
		admin.MapGet("/reminders", (Database db, string? status) => {
			using SqlSession session = db.Open();
			return new { Items = session.Rows("SELECT * FROM reminders WHERE $p0 IS NULL OR status=$p0 ORDER BY due_at", status) };
		});
		admin.MapDelete("/reminders/{reminder_id}", (HttpContext ctx, string reminder_id, Database db, AuditService audit) => {
			using SqlSession session = db.Open();
			JsonObject? cancelled = session.One("UPDATE reminders SET status='cancelled' WHERE reminder_id=$p0 AND status='pending' RETURNING topic", reminder_id);
			if (cancelled is null) {
				throw DomainError.Missing();
			}
			audit.RecordAccount(ctx.AccountId(), ctx.Username(db), ctx.Role(), "reminder.cancel", "reminder", reminder_id, $"取消提醒：{cancelled.Optional("topic")}");
			return Results.NoContent();
		});
		admin.MapGet("/audit-logs", (AuditService audit, string? actor, string? action, string? target_type, int? limit) => new { Items = audit.Query(actor, action, target_type, limit ?? 80) });
	}

	private static string? ImagePath(Database db, MioConfiguration config) {
		string web = Path.GetFullPath(config.WebDistPath);
		return new[] {
			Path.Combine(db.DirectoryPath, "persona-reference.png"),
			Path.Combine(db.DirectoryPath, "mio-full.jpg"),
			Path.Combine(web, "assets", "mio-full.jpg"),
			Path.GetFullPath(Path.Combine("web", "assets", "mio-full.jpg"))
		}.FirstOrDefault(File.Exists);
	}

	private static JsonObject SavePersona(HttpContext ctx, Database db, AuditService audit, JsonObject body, bool rollback) {
		string role = ctx.Role();
		string account_id = ctx.AccountId();
		string username = ctx.Username(db);
		string editor_kind = role is "root" or "owner" ? role : "owner";
		JsonObject saved = db.Write(session => {
			string text = rollback ? session.One("SELECT body FROM persona_versions WHERE version=$p0", body["target_version"])?.Required("body") ?? throw DomainError.Missing() : body.Required("body");
			return session.One("INSERT INTO persona_versions(body,editor_kind,editor_account_id,editor_username,reason,parent_version,created_at) VALUES($p0,$p1,$p2,$p3,$p4,(SELECT max(version) FROM persona_versions),$p5) RETURNING *", text, editor_kind, account_id, username, body.Required("reason"), db.Now)!;
		});
		string summary = rollback
			? $"将人格回滚至第 {body["target_version"]} 版（生成 v{saved["version"]}）：{body.Required("reason")}"
			: $"修订人格生成 v{saved["version"]}：{body.Required("reason")}";
		audit.RecordAccount(account_id, username, role, rollback ? "persona.rollback" : "persona.update", "persona", saved["version"]?.ToString(), summary, new JsonObject { ["version"] = saved["version"]?.DeepClone(), ["target_version"] = body["target_version"]?.DeepClone(), ["reason"] = body.Required("reason") });
		return saved;
	}

	private static JsonObject Episode(JsonObject row, TimeProvider clock, JsonNode config) {
		double elapsed = Math.Max(0, (clock.GetUtcNow() - DateTimeOffset.Parse(row.Required("last_reinforced_at"), CultureInfo.InvariantCulture)).TotalDays);
		double half_life = (double)row["half_life_days"]! * (1 + 0.5 * (long)row["reinforce_count"]!);
		double clarity = (bool)row["pinned"]! ? 1 : Math.Clamp((double)row["base_clarity"]! * Math.Pow(0.5, elapsed / half_life), 0, 1);
		row["current_clarity"] = clarity;
		row["current_tier"] = clarity >= (double)config["vivid_threshold"]! ? "vivid" : clarity >= (double)config["hazy_threshold"]! ? "hazy" : clarity >= (double)config["faint_threshold"]! ? "faint" : "faded";
		return row;
	}
}
