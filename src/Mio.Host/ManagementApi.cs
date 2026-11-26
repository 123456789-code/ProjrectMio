using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Storage;

namespace Mio.Host;

/// <summary>Root 系统管理接口，负责账号、人物档案、通道绑定及外部群聊的增改查。</summary>
internal static class ManagementApi {
	/// <summary>挂载仅限 root 访问的管理端点。</summary>
	public static void Map(RouteGroupBuilder root) {
		root.MapGet("/admin/overview", (Database db) => {
			using SqlSession session = db.Open();
			return new { Accounts = session.Rows("SELECT account_id,username,role,person_id,session_epoch,disabled,created_at,updated_at FROM accounts"), Persons = session.Rows("SELECT * FROM persons"), Bindings = session.Rows("SELECT * FROM channel_bindings"), Groups = session.Rows("SELECT * FROM conversations WHERE kind='group'") };
		});
		root.MapPost("/admin/accounts", (HttpContext ctx, JsonObject body, IdentityRepository identities, AuditService audit) => {
			JsonObject created = identities.Create(body);
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "admin.account.create", "account", created.Optional("account_id"), $"创建账号：{created.Optional("username")} ({created.Optional("role")})", body);
			return Results.Json(created, statusCode: 201);
		});
		root.MapPatch("/admin/accounts/{account_id}", (HttpContext ctx, string account_id, JsonObject body, IdentityRepository identities, AuditService audit) => {
			JsonObject updated = identities.PatchAccount(account_id, body);
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "admin.account.patch", "account", account_id, $"更新账号：{updated.Optional("username")} ({updated.Optional("role")})", body);
			return updated;
		});
		root.MapPatch("/admin/persons/{person_id}", (HttpContext ctx, string person_id, JsonObject body, Database db, AuditService audit) => {
			if (body.ContainsKey("sync_proactive_channels")) {
				if (body["sync_proactive_channels"] is not JsonArray array || array.Any(item => item?.GetValueKind() != System.Text.Json.JsonValueKind.String)) {
					throw DomainError.Invalid("同步通道必须为字符串数组");
				}
			}
			if (body.Number("daily_quota_override") < -1) {
				throw DomainError.Invalid("额度必须至少为 -1");
			}
			JsonObject updated = Patch(db, "persons", "person_id", person_id, body, "display_name", "preferred_name", "notes", "preferred_channel", "sync_proactive_channels_json", "daily_quota_override", "use_shared_pool");
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "admin.person.patch", "person", person_id, $"更新人物配置：{updated.Optional("display_name")}", body);
			return updated;
		});
		root.MapPost("/admin/bindings", (HttpContext ctx, JsonObject body, IdentityRepository identities, AuditService audit) => {
			JsonObject bound = identities.Bind(body);
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "admin.binding.create", "binding", bound.Optional("binding_id"), $"新增通道绑定：{bound.Optional("channel_type")}:{bound.Optional("external_user_id")}", body);
			return Results.Json(bound, statusCode: 201);
		});
		root.MapDelete("/admin/bindings/{binding_id}", (HttpContext ctx, string binding_id, IdentityRepository identities, AuditService audit) => {
			identities.Revoke(binding_id);
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "admin.binding.revoke", "binding", binding_id, $"软撤销通道绑定：{binding_id}");
			return Results.NoContent();
		});
		root.MapPost("/admin/groups", (HttpContext ctx, JsonObject body, Database db, AuditService audit) => {
			string channel = body.Required("channel_type");
			string external = body.Required("external_conversation_id");
			string suffix = "group:" + channel + ":" + external;
			using SqlSession session = db.Open();
			JsonObject row = session.One("INSERT INTO conversations(conversation_id,kind,isolation_scope_id,title,channel_type,external_conversation_id,group_manager_person_id,quota_policy_json,created_at,updated_at) VALUES($p0,'group',$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p7) RETURNING *", "conv:" + suffix, "scope:" + suffix, body.Required("title"), channel, external, body["group_manager_person_id"], body["quota_policy"]?.ToJsonString(), db.Now)!;
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "admin.group.create", "group", row.Optional("conversation_id"), $"登记群聊：{row.Optional("title")}", body);
			return Results.Json(row, statusCode: 201);
		});
		root.MapPatch("/admin/groups/{conversation_id}", (HttpContext ctx, string conversation_id, JsonObject body, Database db, AuditService audit) => {
			JsonObject updated = Patch(db, "conversations", "conversation_id", conversation_id, body, "title", "group_manager_person_id", "quota_policy_json");
			audit.RecordAccount(ctx.AccountId(), ctx.Username(), ctx.Role(), "admin.group.patch", "group", conversation_id, $"更新群聊配置：{updated.Optional("title")}", body);
			return updated;
		});
	}

	// The caller supplies all identifiers. Only values originate in HTTP requests.
	internal static JsonObject Patch(Database db, string table, string primary, string id, JsonObject body, params string[] allowed) {
		var assignments = new List<string> { "updated_at=$p1" };
		var values = new List<object?> { id, db.Now };
		foreach (string column in allowed) {
			bool json = column.EndsWith("_json", StringComparison.Ordinal);
			string prop = json ? column[..^5] : column;
			if (body.TryGetPropertyValue(prop, out JsonNode? value)) {
				ValidateColumnValue(column, value);
				assignments.Add($"{column}=$p{values.Count}");
				values.Add(json ? value?.ToJsonString() : value);
			}
		}
		string predicate = table == "conversations" ? " AND kind='group'" : "";
		return db.Write(session => session.One($"UPDATE {table} SET {string.Join(',', assignments)} WHERE {primary}=$p0{predicate} RETURNING *", [.. values]) ?? throw DomainError.Missing());
	}

	private static void ValidateColumnValue(string column, JsonNode? value) {
		switch (column) {
		case "pinned":
		case "disabled":
			if (value is not JsonValue bool_val || !bool_val.TryGetValue<bool>(out _)) {
				throw DomainError.Invalid($"字段 {column} 必须为布尔值");
			}
			break;
		case "use_shared_pool":
			if (value is not null && (value is not JsonValue nullable_bool || !nullable_bool.TryGetValue<bool>(out _))) {
				throw DomainError.Invalid("字段 use_shared_pool 必须为布尔值或 null");
			}
			break;
		case "daily_quota_override":
			if (value is not null && (value is not JsonValue quota_val || !quota_val.TryGetValue<int>(out _))) {
				throw DomainError.Invalid("字段 daily_quota_override 必须为整数或 null");
			}
			break;
		case "priority":
			if (value is not JsonValue priority_val || !priority_val.TryGetValue<int>(out _)) {
				throw DomainError.Invalid("字段 priority 必须为整数");
			}
			break;
		case "importance":
			if (value is not JsonValue imp_val || !imp_val.TryGetValue<double>(out double imp) || double.IsNaN(imp) || imp < 0.1 || imp > 1.0) {
				throw DomainError.Invalid("字段 importance 必须为 0.1 到 1.0 之间的数字");
			}
			break;
		case "display_name":
		case "notes":
		case "preferred_channel":
		case "title":
		case "description":
		case "status":
		case "vivid_text":
		case "hazy_text":
		case "faint_text":
		case "body":
		case "state":
		case "last_touched_at":
			if (value is not JsonValue str_val || str_val.GetValueKind() != System.Text.Json.JsonValueKind.String) {
				throw DomainError.Invalid($"字段 {column} 必须为字符串");
			}
			break;
		case "preferred_name":
		case "group_manager_person_id":
			if (value is not null && (value is not JsonValue opt_str || opt_str.GetValueKind() != System.Text.Json.JsonValueKind.String)) {
				throw DomainError.Invalid($"字段 {column} 必须为字符串或 null");
			}
			break;
		case "sync_proactive_channels_json":
			if (value is null) {
				throw DomainError.Invalid("同步通道不能为 null");
			}
			break;
		}
	}
}
