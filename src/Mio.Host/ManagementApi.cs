using System.Text.Json.Nodes;
using Mio.Core.Domain;
using Mio.Core.Storage;

namespace Mio.Host;

internal static class ManagementApi {
	public static void Map(RouteGroupBuilder root) {
		root.MapGet("/admin/overview", (Database db) => {
			using SqlSession session = db.Open();
			return new { Accounts = session.Rows("SELECT account_id,username,role,person_id,session_epoch,disabled,created_at,updated_at FROM accounts"), Persons = session.Rows("SELECT * FROM persons"), Bindings = session.Rows("SELECT * FROM channel_bindings"), Groups = session.Rows("SELECT * FROM conversations WHERE kind='group'") };
		});
		root.MapPost("/admin/accounts", (JsonObject body, IdentityRepository identities) => Results.Json(identities.Create(body), statusCode: 201));
		root.MapPatch("/admin/accounts/{account_id}", (string account_id, JsonObject body, IdentityRepository identities) => identities.PatchAccount(account_id, body));
		root.MapPatch("/admin/persons/{person_id}", (string person_id, JsonObject body, Database db) => {
			if (body["sync_proactive_channels"] is JsonNode sync && (sync is not JsonArray array || array.Any(item => item?.GetValueKind() != System.Text.Json.JsonValueKind.String))) {
				throw DomainError.Invalid("同步通道必须为字符串数组");
			}
			if (body.Number("daily_quota_override") < -1) {
				throw DomainError.Invalid("额度必须至少为 -1");
			}
			return Patch(db, "persons", "person_id", person_id, body, "display_name", "preferred_name", "notes", "preferred_channel", "sync_proactive_channels_json", "daily_quota_override", "use_shared_pool");
		});
		root.MapPost("/admin/bindings", (JsonObject body, IdentityRepository identities) => Results.Json(identities.Bind(body), statusCode: 201));
		root.MapDelete("/admin/bindings/{binding_id}", (string binding_id, IdentityRepository identities) => {
			identities.Revoke(binding_id);
			return Results.NoContent();
		});
		root.MapPost("/admin/groups", (JsonObject body, Database db) => {
			string channel = body.Required("channel_type");
			string external = body.Required("external_conversation_id");
			string suffix = "group:" + channel + ":" + external;
			using SqlSession session = db.Open();
			JsonObject row = session.One("INSERT INTO conversations(conversation_id,kind,isolation_scope_id,title,channel_type,external_conversation_id,group_manager_person_id,quota_policy_json,created_at,updated_at) VALUES($p0,'group',$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p7) RETURNING *", "conv:" + suffix, "scope:" + suffix, body.Required("title"), channel, external, body["group_manager_person_id"], body["quota_policy"]?.ToJsonString(), db.Now)!;
			return Results.Json(row, statusCode: 201);
		});
		root.MapPatch("/admin/groups/{conversation_id}", (string conversation_id, JsonObject body, Database db) => Patch(db, "conversations", "conversation_id", conversation_id, body, "title", "group_manager_person_id", "quota_policy_json"));
	}

	// The caller supplies all identifiers. Only values originate in HTTP requests.
	internal static JsonObject Patch(Database db, string table, string primary, string id, JsonObject body, params string[] allowed) {
		var assignments = new List<string> { "updated_at=$p1" };
		var values = new List<object?> { id, db.Now };
		foreach (string column in allowed) {
			bool json = column.EndsWith("_json", StringComparison.Ordinal);
			if (body.TryGetPropertyValue(json ? column[..^5] : column, out JsonNode? value)) {
				assignments.Add($"{column}=$p{values.Count}");
				values.Add(json ? value?.ToJsonString() : value);
			}
		}
		string predicate = table == "conversations" ? " AND kind='group'" : "";
		using SqlSession session = db.Open();
		return session.One($"UPDATE {table} SET {string.Join(',', assignments)} WHERE {primary}=$p0{predicate} RETURNING *", [.. values]) ?? throw DomainError.Missing();
	}
}
