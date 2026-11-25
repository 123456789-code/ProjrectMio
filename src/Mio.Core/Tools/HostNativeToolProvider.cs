using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core.Chat;
using Mio.Core.Domain;
using Mio.Core.Plugins;
using Mio.Core.Storage;

namespace Mio.Core.Tools;

/// <summary>工具提供方抽象基类，内置简洁的参数 Schema 定义辅助方法。</summary>
public abstract class ToolProvider : IToolProvider {
	public abstract string Name { get; }
	public abstract IReadOnlyList<ToolDefinition> GetTools();
	public abstract Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token);

	protected ToolDefinition Define(string name, string description, string fields = "") {
		var properties = new JsonObject();
		var required = new JsonArray();
		foreach (string field in fields.Split(' ', StringSplitOptions.RemoveEmptyEntries)) {
			string key = field.TrimEnd('?');
			properties[key] = key == "recipient" ? JsonNode.Parse("""{"type":"object","properties":{"person_id":{"type":"string"},"conversation_id":{"type":"string"}}}""") : new JsonObject { ["type"] = key is "limit" or "priority" or "max_chars" ? "integer" : "string" };
			if (field == key) {
				required.Add(key);
			}
		}
		return new() { Name = name, Category = Name == "mio-core" ? "host_native" : "utility", Provider = Name, Description = description, InputSchema = new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = required } };
	}
}

/// <summary>宿主原生核心工具集，提供发消息、查联系人、翻历史、记忆事实、改人格、管兴趣点与提醒等能力。</summary>
public sealed class HostNativeToolProvider(Database db, ChatRepository chat, RuntimeConfig config, ContextBuilder builder, MioConfiguration settings, TimeZoneInfo zone, AuditService audit) : ToolProvider {
	private const long MAX_INLINE_IMAGE_BYTES = 10 * 1024 * 1024;
	public override string Name => "mio-core";
	public override IReadOnlyList<ToolDefinition> GetTools() {
		return [
			Define("send_message", "向当前会话或指定收件人发送消息", "text recipient? channel_override?"),
			Define("contacts_list", "搜索人物、备注、可用通道与私聊活跃状态", "query?"), Define("contacts_get", "读取人物、备注、私聊活跃状态与绑定信息", "person_id"),
			Define("contacts_update", "更新人物的称呼与跨会话关系备注（仅主人主线可用，更新后该人物所在会话立即可见）", "person_id preferred_name? notes?"),
			Define("history_search", "检索历史档案（在主人主线中支持跨会话检索，非主人场合仅限当前隔离域）", "query conversation_id? person_id? limit?"), Define("history_read", "按时间翻阅历史（在主人主线中可翻阅其他会话，非主人场合仅限当前隔离域）", "conversation_id before_message_id? limit?"),
			Define("memory_recall", "回想经历与事实（包含公共记忆；在主人主线中支持跨会话检索并可按 person_id 或 scope 筛选）", "query? limit? person_id? scope?"),
			Define("fact_commit", "维护事实：upsert、supersede、disable；在主人主线中可用 scope（current/global/person:<id>）或 person_id 写入跨会话/人物专属记忆", "action fact_id? category? subject? body? valid_until? scope? person_id?"),
			Define("persona_update", "修改人格：patch 替换 find，replace 重写全文", "mode find? body reason"), Define("thought_note", "更新短便签，空正文清除", "body"),
			Define("poi_manage", "管理兴趣点：list、upsert、status、delete", "action poi_id? title? description? status? notes? priority?"),
			Define("schedule_wake", "管理提醒：create、cancel、list", "action reminder_id? at? topic? purpose? target_person_id?"),
			Define("quiet_until", "设置静音截止时间或 clear", "at"), Define("runtime_status", "查看当前运行状态"), Define("persona_reference_image", "查看角色设定图"),
			Define("attachment_read", "读取当前隔离域内的聊天附件（图片直接返回图像，其他文件拷入领地返回路径）", "attachment_id")
		];
	}

	public override async Task<JsonNode?> InvokeAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		JsonNode? result = await DispatchAsync(name, arguments, cancellation_token);
		return LocalTime.LocalizeTree(result, zone);
	}

	/// <summary>根据工具名分发执行原生能力，并对返回结果做本地时区转换。</summary>
	private async Task<JsonNode?> DispatchAsync(string name, JsonObject arguments, CancellationToken cancellation_token) {
		TurnContext turn = TurnContext.Current;
		using SqlSession session = db.Open();
		string? action = arguments.Optional("action");
		int limit = arguments.Number("limit") ?? 20;
		string query = arguments.Optional("query") ?? "";
		switch (name) {
		case "send_message":
			return await SendAsync(turn, arguments, cancellation_token);
		case "contacts_list":
		case "contacts_get":
			string? person = name == "contacts_get" ? arguments.Required("person_id") : null;
			List<JsonObject> contacts = session.Rows("SELECT * FROM persons WHERE ($p0 IS NULL OR person_id=$p0) AND instr(display_name||' '||coalesce(preferred_name,'')||' '||coalesce(notes,''),$p1)>0", person, query);
			foreach (JsonObject contact in contacts) {
				List<JsonObject> bindings = session.Rows("SELECT channel_type,channel_instance_id,external_user_id FROM channel_bindings WHERE person_id=$p0 AND active=1", contact["person_id"]);
				foreach (JsonObject binding in bindings) {
					string resolved = ResolveChannelInstance(turn.Plugins, binding.Required("channel_type"), binding.Required("channel_instance_id"));
					binding["enabled"] = turn.Plugins.IsEnabled(resolved);
				}
				contact["bindings"] = new JsonArray([.. bindings]);
				JsonObject? conv = session.One("SELECT conversation_id,isolation_scope_id,last_message_at,(SELECT count(*) FROM messages m WHERE m.conversation_id=c.conversation_id AND m.sender_kind IN ('person','mio')) AS message_count FROM conversations c WHERE owner_person_id=$p0 AND kind IN ('private','owner_unified') ORDER BY kind='owner_unified' DESC LIMIT 1", contact["person_id"]);
				if (conv is not null) {
					contact["conversation_id"] = conv["conversation_id"]?.DeepClone();
					contact["isolation_scope_id"] = conv["isolation_scope_id"]?.DeepClone();
					contact["last_message_at"] = conv["last_message_at"]?.DeepClone();
					contact["message_count"] = conv["message_count"]?.DeepClone();
				}
			}
			return person is null ? new JsonArray([.. contacts]) : contacts.SingleOrDefault() ?? throw DomainError.Missing();
		case "contacts_update": {
			if (turn.Scope != "scope:owner") {
				throw DomainError.Forbidden();
			}
			string target_person = arguments.Required("person_id");
			bool has_preferred = arguments.TryGetPropertyValue("preferred_name", out JsonNode? preferred_node);
			bool has_notes = arguments.TryGetPropertyValue("notes", out JsonNode? notes_node);
			if (!has_preferred && !has_notes) {
				throw DomainError.Invalid("至少需要提供 preferred_name 或 notes");
			}
			JsonObject updated = db.Write(writer => {
				JsonObject existing = writer.One("SELECT * FROM persons WHERE person_id=$p0", target_person) ?? throw DomainError.Missing();
				string? preferred = has_preferred ? preferred_node?.ToString() : existing.Optional("preferred_name");
				string notes = has_notes ? notes_node?.ToString() ?? "" : existing.Optional("notes") ?? "";
				return writer.One("UPDATE persons SET preferred_name=$p1,notes=$p2,updated_at=$p3 WHERE person_id=$p0 RETURNING *", target_person, preferred, notes, db.Now)!;
			});
			audit.RecordMio("contacts.update", "person", target_person, $"澪更新人物备注：{updated.Optional("display_name")}", arguments);
			return updated;
		}
		case "history_search":
		case "history_read": {
			bool search = name == "history_search";
			bool is_owner_scope = turn.Scope == "scope:owner";
			string? conversation = search ? arguments.Optional("conversation_id") : arguments.Required("conversation_id");
			string? person_filter = arguments.Optional("person_id");
			string scope_clause = is_owner_scope ? "1=1" : "isolation_scope_id=$p0";
			string person_clause = is_owner_scope
				? "($p2 IS NULL OR sender_person_id=$p2 OR conversation_id='conv:person:'||$p2)"
				: "($p2 IS NULL OR sender_person_id=$p2)";
			string sql = $"SELECT '[历史档案]' AS source,message_id,conversation_id,isolation_scope_id,sender_person_id,sender_display_name,content_text,attachments_json,created_at FROM messages WHERE {scope_clause} AND ($p1 IS NULL OR conversation_id=$p1) AND {person_clause} AND ($p3 IS NULL OR rowid<(SELECT rowid FROM messages WHERE message_id=$p3 AND conversation_id=$p1))";
			string fts = search ? " AND (rowid IN (SELECT rowid FROM messages_fts WHERE messages_fts MATCH $p5) OR instr(content_text,$p6)>0)" : "";
			object?[] values = [turn.Scope, conversation, person_filter, arguments.Optional("before_message_id"), limit];
			List<JsonObject> rows = session.Rows(sql + fts + " ORDER BY rowid DESC LIMIT $p4", search ? [.. values, "\"" + arguments.Required("query").Replace("\"", "\"\"") + "\"", query] : values);
			rows.Reverse();
			return new JsonArray([.. rows]);
		}
		case "memory_recall": {
			bool is_owner_scope = turn.Scope == "scope:owner";
			string? filter_scope = ResolveRecallFilterScope(turn, session, arguments);
			return builder.Memories(turn.Scope, query, limit, limit, true, is_owner_scope, filter_scope);
		}
		case "fact_commit": {
			(string target_scope, string? subject_person_id) = ResolveFactScope(turn, session, arguments);
			JsonObject fact = db.Write(writer => CommitFact(db, writer, target_scope, arguments, subject_person_id));
			if (action is "disable" or "supersede") {
				await turn.Engine.RotateScopeAsync(target_scope == ContextBuilder.GLOBAL_SCOPE ? turn.Scope : target_scope, cancellation_token);
			}
			audit.RecordMio("memory.fact." + action, "fact", fact.Optional("fact_id"), $"澪更新精确事实：{fact.Optional("subject")}", new JsonObject { ["action"] = action, ["scope"] = target_scope, ["subject"] = fact.Optional("subject"), ["subject_person_id"] = subject_person_id });
			return fact;
		}
		case "persona_update":
			JsonObject persona = db.Write(writer => {
				JsonObject? previous = writer.One("SELECT * FROM persona_versions ORDER BY version DESC LIMIT 1");
				string body = arguments.Required("body");
				if (arguments.Required("mode") == "patch") {
					string find = arguments.Required("find");
					string original = previous?.Required("body") ?? "";
					if (!original.Contains(find, StringComparison.Ordinal)) {
						throw DomainError.Invalid("未找到要替换的人格片段");
					}
					body = original.Replace(find, body, StringComparison.Ordinal);
				}
				else if (arguments.Required("mode") != "replace") {
					throw DomainError.Invalid("未知人格编辑模式");
				}
				return writer.One("INSERT INTO persona_versions(body,editor_kind,editor_username,reason,parent_version,created_at) VALUES($p0,'mio','御坂澪',$p1,$p2,$p3) RETURNING *", body, arguments.Required("reason"), previous?["version"], db.Now)!;
			});
			audit.RecordMio("persona.update", "persona", persona["version"]?.ToString(), $"澪自主修订人格至 v{persona["version"]}：{arguments.Required("reason")}", new JsonObject { ["mode"] = arguments.Required("mode"), ["version"] = persona["version"]?.DeepClone(), ["reason"] = arguments.Required("reason") });
			return persona;
		case "thought_note":
			string note = arguments.Optional("body") ?? "";
			return db.Write(writer => {
				writer.Execute("DELETE FROM thought_notes WHERE isolation_scope_id=$p0", turn.Scope);
				return note.Length == 0 ? null : writer.One("INSERT INTO thought_notes(note_id,isolation_scope_id,body,updated_at) VALUES($p0,$p1,$p2,$p3) RETURNING *", Database.Id(), turn.Scope, note, db.Now);
			});
		case "poi_manage":
			JsonNode? poi_result = Poi(session, arguments);
			if (action is "upsert" or "status" or "delete") {
				audit.RecordMio("poi." + action, "poi", poi_result?["poi_id"]?.ToString() ?? arguments.Optional("poi_id"), $"澪维护兴趣点 ({action})：{poi_result?["title"] ?? arguments.Optional("title")}", arguments);
			}
			return poi_result;
		case "schedule_wake":
			JsonNode? wake = action switch {
				"list" => new JsonArray([.. session.Rows("SELECT * FROM reminders WHERE target_conversation_id=$p0 ORDER BY due_at", turn.ConversationId)]),
				"cancel" => session.One("UPDATE reminders SET status='cancelled' WHERE reminder_id=$p0 AND status='pending' AND target_conversation_id=$p1 RETURNING *", arguments.Required("reminder_id"), turn.ConversationId) ?? throw DomainError.Missing(),
				"create" => session.One("INSERT INTO reminders(reminder_id,purpose,target_person_id,target_conversation_id,topic,due_at,status,created_at) VALUES($p0,$p1,$p2,$p3,$p4,$p5,'pending',$p6) RETURNING *", Database.Id(), arguments.Optional("purpose") ?? "reminder", arguments.Optional("target_person_id"), turn.ConversationId, arguments.Required("topic"), Time(arguments.Required("at")), db.Now),
				_ => throw DomainError.Invalid("未知提醒操作")
			};
			if (action is "create" or "cancel") {
				audit.RecordMio("reminder." + action, "reminder", wake?["reminder_id"]?.ToString(), $"澪{action}提醒：{wake?["topic"] ?? arguments.Optional("topic")}", arguments);
			}
			return wake;
		case "quiet_until":
			string at = arguments.Required("at");
			JsonNode? quiet = config.Patch(new JsonObject { ["initiative"] = new JsonObject { ["quiet_until"] = at == "clear" ? null : Time(at) } })["initiative"]!["quiet_until"]?.DeepClone();
			audit.RecordMio("config.quiet_until", "config", "initiative.quiet_until", $"澪设置静音时间：{at}", new JsonObject { ["at"] = at, ["resolved"] = quiet?.DeepClone() });
			return quiet is JsonValue qv && qv.TryGetValue(out string? qiso) ? JsonValue.Create(LocalTime.Format(qiso, zone)) : quiet;
		case "runtime_status":
			DateTimeOffset now = db.Clock.GetUtcNow();
			return JsonSerializer.SerializeToNode(new {
				Host = Environment.MachineName,
				Now = LocalTime.NowSummary(now, zone),
				Timezone = zone.Id,
				Engine = new { turn.Engine.Name, turn.Engine.Ready, turn.Engine.ActiveScopeCount },
				Channels = turn.Plugins.Statuses(),
				Tools = turn.Plugins.Tools().Select(tool => tool.Name),
				Queues = session.One("SELECT (SELECT count(*) FROM messages WHERE status='queued') AS messages,(SELECT count(*) FROM deliveries WHERE status='queued') AS deliveries,(SELECT count(*) FROM approvals WHERE status='pending') AS approvals,(SELECT count(*) FROM reminders WHERE status='pending') AS reminders")
			}, Database.Json);
		case "persona_reference_image":
			if (settings.FindReferenceImage(db.DirectoryPath) is not (string path, string mime)) {
				return null;
			}
			return new JsonObject { ["type"] = "image", ["mimeType"] = mime, ["data"] = Convert.ToBase64String(await File.ReadAllBytesAsync(path, cancellation_token)) };
		case "attachment_read":
			return await ReadAttachmentAsync(turn, session, arguments.Required("attachment_id"), cancellation_token);
		default:
			throw DomainError.Missing();
		}
	}

	private async Task<JsonObject> ReadAttachmentAsync(TurnContext turn, SqlSession session, string attachment_id, CancellationToken cancellation_token) {
		JsonObject file = session.One("SELECT a.*,c.isolation_scope_id FROM attachments a JOIN conversations c ON c.conversation_id=a.conversation_id WHERE a.attachment_id=$p0", attachment_id) ?? throw DomainError.Missing();
		if (file.Required("isolation_scope_id") != turn.Scope) {
			throw DomainError.Forbidden();
		}
		string? storage = file.Optional("storage_path");
		if (storage is null) {
			throw new DomainError(410, "BLOB_GONE", "附件原件已清理");
		}
		string blob = chat.BlobPath(storage);
		if (!File.Exists(blob)) {
			throw new DomainError(410, "BLOB_GONE", "附件原件不存在");
		}
		string kind = file.Required("kind");
		string original_name = file.Required("original_name");
		string mime_type = file.Required("mime_type");
		long size_bytes = new FileInfo(blob).Length;
		if (kind == "image" && size_bytes <= MAX_INLINE_IMAGE_BYTES) {
			byte[] bytes = await File.ReadAllBytesAsync(blob, cancellation_token);
			return new JsonObject {
				["type"] = "image",
				["mimeType"] = mime_type,
				["data"] = Convert.ToBase64String(bytes),
				["attachment_id"] = attachment_id,
				["original_name"] = original_name,
				["size_bytes"] = size_bytes
			};
		}
		if (!string.IsNullOrWhiteSpace(settings.TerritoryRoot)) {
			var area = new Territory(settings);
			string safe_name = SanitizeFileName(original_name);
			string prefix = attachment_id.Length >= 8 ? attachment_id[..8] : attachment_id;
			string relative = Path.Combine("inbox", "attachments", $"{prefix}_{safe_name}");
			string destination = area.Resolve(relative);
			Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
			File.Copy(blob, destination, overwrite: true);
			return new JsonObject {
				["attachment_id"] = attachment_id,
				["kind"] = kind,
				["original_name"] = original_name,
				["mime_type"] = mime_type,
				["size_bytes"] = size_bytes,
				["territory_path"] = relative.Replace('\\', '/'),
				["full_path"] = destination
			};
		}
		return new JsonObject {
			["attachment_id"] = attachment_id,
			["kind"] = kind,
			["original_name"] = original_name,
			["mime_type"] = mime_type,
			["size_bytes"] = size_bytes,
			["error"] = "未配置 TerritoryRoot，无法将非图片附件导出到领地"
		};
	}

	private static string SanitizeFileName(string name) {
		string base_name = Path.GetFileName(name);
		if (string.IsNullOrWhiteSpace(base_name)) {
			return "attachment";
		}
		char[] invalid = Path.GetInvalidFileNameChars();
		string cleaned = new([.. base_name.Select(ch => invalid.Contains(ch) || ch is '/' or '\\' ? '_' : ch)]);
		cleaned = cleaned.Trim().Trim('.');
		return string.IsNullOrWhiteSpace(cleaned) ? "attachment" : cleaned;
	}

	private string Time(string value) {
		if (value.Length > 1 && double.TryParse(value[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out double amount) && value[^1] is 'm' or 'h' or 'd') {
			return Database.Format(db.Clock.GetUtcNow() + (value[^1] switch { 'm' => TimeSpan.FromMinutes(amount), 'h' => TimeSpan.FromHours(amount), _ => TimeSpan.FromDays(amount) }));
		}
		if (DateTime.TryParseExact(value, ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime local)) {
			return Database.Format(TimeZoneInfo.ConvertTimeToUtc(local, zone));
		}
		return Database.Format(DateTimeOffset.Parse(value, CultureInfo.InvariantCulture));
	}

	private static string? ResolveRecallFilterScope(TurnContext turn, SqlSession session, JsonObject arguments) {
		string? requested_scope = arguments.Optional("scope");
		string? requested_person = arguments.Optional("person_id");
		if (string.IsNullOrWhiteSpace(requested_scope) && string.IsNullOrWhiteSpace(requested_person)) {
			return null;
		}
		bool is_owner = turn.Scope == "scope:owner";
		if (!string.IsNullOrWhiteSpace(requested_person)) {
			if (!is_owner) {
				string expected = "scope:person:" + requested_person;
				if (turn.Scope != expected) {
					throw DomainError.Forbidden();
				}
				return turn.Scope;
			}
			bool owner_person = session.Count("SELECT count(*) FROM conversations WHERE conversation_id='conv:owner' AND owner_person_id=$p0", requested_person) > 0;
			return owner_person ? "scope:owner" : "scope:person:" + requested_person;
		}
		string normalized = requested_scope!.Trim();
		string resolved = normalized switch {
			"current" => turn.Scope,
			"global" or ContextBuilder.GLOBAL_SCOPE => ContextBuilder.GLOBAL_SCOPE,
			"owner" => "scope:owner",
			_ when normalized.StartsWith("person:", StringComparison.Ordinal) => "scope:" + normalized,
			_ when normalized.StartsWith("scope:", StringComparison.Ordinal) => normalized,
			_ => throw DomainError.Invalid("无效的检索作用域")
		};
		if (!is_owner && resolved != turn.Scope && resolved != ContextBuilder.GLOBAL_SCOPE) {
			throw DomainError.Forbidden();
		}
		return resolved;
	}

	private static (string Scope, string? SubjectPersonId) ResolveFactScope(TurnContext turn, SqlSession session, JsonObject arguments) {
		string? requested_scope = arguments.Optional("scope");
		string? requested_person = arguments.Optional("person_id");
		if (string.IsNullOrWhiteSpace(requested_scope) && string.IsNullOrWhiteSpace(requested_person)) {
			return (turn.Scope, null);
		}
		if (turn.Scope != "scope:owner") {
			if (string.IsNullOrWhiteSpace(requested_person) && requested_scope is "current" or null) {
				return (turn.Scope, null);
			}
			throw DomainError.Forbidden();
		}
		if (!string.IsNullOrWhiteSpace(requested_person)) {
			if (session.Count("SELECT count(*) FROM persons WHERE person_id=$p0", requested_person) == 0) {
				throw DomainError.Missing();
			}
			bool owner_person = session.Count("SELECT count(*) FROM conversations WHERE conversation_id='conv:owner' AND owner_person_id=$p0", requested_person) > 0;
			return (owner_person ? "scope:owner" : "scope:person:" + requested_person, requested_person);
		}
		string normalized = requested_scope!.Trim();
		if (normalized is "current" or "owner" or "scope:owner") {
			return ("scope:owner", null);
		}
		if (normalized is "global" or ContextBuilder.GLOBAL_SCOPE) {
			return (ContextBuilder.GLOBAL_SCOPE, null);
		}
		if (normalized.StartsWith("person:", StringComparison.Ordinal) || normalized.StartsWith("scope:person:", StringComparison.Ordinal)) {
			string pid = normalized.StartsWith("scope:person:", StringComparison.Ordinal) ? normalized[13..] : normalized[7..];
			if (session.Count("SELECT count(*) FROM persons WHERE person_id=$p0", pid) == 0) {
				throw DomainError.Missing();
			}
			bool owner_person = session.Count("SELECT count(*) FROM conversations WHERE conversation_id='conv:owner' AND owner_person_id=$p0", pid) > 0;
			return (owner_person ? "scope:owner" : "scope:person:" + pid, pid);
		}
		if (normalized.StartsWith("scope:", StringComparison.Ordinal)) {
			return (normalized, null);
		}
		throw DomainError.Invalid("无效的目标作用域");
	}

	internal static JsonObject CommitFact(Database db, SqlSession session, string scope, JsonObject args, string? subject_person_id = null) {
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

	private JsonNode? Poi(SqlSession session, JsonObject args) {
		string? id = args.Optional("poi_id");
		switch (args.Required("action")) {
		case "list":
			return new JsonArray([.. session.Rows("SELECT * FROM poi_items ORDER BY priority DESC,updated_at DESC")]);
		case "status":
			return session.One("UPDATE poi_items SET status=$p1,last_touched_at=$p2,updated_at=$p2 WHERE poi_id=$p0 RETURNING *", id, args.Required("status"), db.Now) ?? throw DomainError.Missing();
		case "delete":
			return session.One("DELETE FROM poi_items WHERE poi_id=$p0 RETURNING *", id) ?? throw DomainError.Missing();
		case "upsert":
			return session.One("""
				INSERT INTO poi_items VALUES($p0,coalesce($p1,(SELECT title FROM poi_items WHERE poi_id=$p0)),coalesce($p2,''),coalesce($p3,'active'),coalesce($p4,50),coalesce($p5,''),$p6,$p6,$p6)
				ON CONFLICT(poi_id) DO UPDATE SET title=excluded.title,description=coalesce($p2,description),status=coalesce($p3,status),priority=coalesce($p4,priority),notes=coalesce($p5,notes),last_touched_at=$p6,updated_at=$p6 RETURNING *
				""", id ?? Database.Id(), args.Optional("title"), args.Optional("description"), args.Optional("status"), args.Number("priority"), args.Optional("notes"), db.Now);
		default:
			throw DomainError.Invalid("未知兴趣点操作");
		}
	}

	/// <summary>将模型发出的消息写入数据库，并按来源通道或主动同步配置路由投递到外部插件。</summary>
	private async Task<JsonObject> SendAsync(TurnContext turn, JsonObject args, CancellationToken token) {
		string text = args.Required("text");
		string message_id = Database.Id();
		JsonObject? recipient = args["recipient"]?.AsObject();
		string? person = recipient?.Optional("person_id");
		string? target = person == "owner" ? "conv:owner" : recipient?.Optional("conversation_id");
		using SqlSession session = db.Open();
		JsonObject conversation = person is null || target is not null ? session.One("SELECT * FROM conversations WHERE conversation_id=$p0", target ?? turn.ConversationId) ?? throw DomainError.Missing() : session.One("SELECT * FROM conversations WHERE owner_person_id=$p0 AND kind IN ('private','owner_unified')", person) ?? throw DomainError.Missing();
		string conversation_id = conversation.Required("conversation_id");
		string? owner = conversation.Optional("owner_person_id");
		string? channel = args.Optional("channel_override");
		JsonNode? incoming = turn.Messages.LastOrDefault();
		string[] sync = session.One("SELECT sync_proactive_channels_json FROM persons WHERE person_id=$p0", owner)?.Strings("sync_proactive_channels") ?? [];
		List<JsonObject> routes = session.Rows("SELECT channel_type,channel_instance_id,external_user_id AS target_address FROM channel_bindings WHERE person_id=$p0 AND active=1", owner);
		if (conversation.Optional("external_conversation_id") is string group) {
			foreach (IChannelPlugin plugin in turn.Plugins.EnabledChannels.Where(plugin => plugin.ChannelType == conversation.Optional("channel_type"))) {
				routes.Add(new JsonObject { ["channel_type"] = plugin.ChannelType, ["channel_instance_id"] = plugin.ChannelId, ["target_address"] = group });
			}
		}
		if (recipient is null && channel is null && incoming?["channel_instance_id"] is JsonValue inbound_instance) {
			string? address = conversation.Optional("external_conversation_id") ?? (string?)incoming["sender_external_id"];
			routes.Clear();
			if (address is not null) {
				routes.Add(new JsonObject { ["channel_type"] = (string?)incoming["source_channel"], ["channel_instance_id"] = inbound_instance.ToString(), ["target_address"] = address });
			}
		}
		var deliveries = new JsonArray();
		string reply_source = turn.SourceChannelOverride ?? (recipient is null ? (string?)incoming?["source_channel"] ?? "web" : "mio_initiative");
		JsonObject message = db.Write(writer => {
			JsonObject row = writer.One("INSERT INTO messages(message_id,conversation_id,isolation_scope_id,sender_kind,sender_display_name,source_channel,content_text,trace_id,created_at) VALUES($p0,$p1,$p2,'mio','御坂澪',$p6,$p3,$p4,$p5) RETURNING *", message_id, conversation_id, conversation["isolation_scope_id"], text, turn.TraceId, db.Now, reply_source)!;
			writer.Execute("UPDATE conversations SET updated_at=$p1,last_message_at=$p1 WHERE conversation_id=$p0", conversation_id, db.Now);
			foreach (JsonObject route in routes) {
				string type = route.Required("channel_type");
				string raw_instance = route.Required("channel_instance_id");
				string instance = ResolveChannelInstance(turn.Plugins, type, raw_instance);
				bool selected;
				if (channel is not null) {
					selected = channel == instance || channel == raw_instance || channel == type;
				}
				else if (recipient is null && turn.SourceChannelOverride is null) {
					selected = (string?)incoming?["source_channel"] == type && ((string?)incoming?["channel_instance_id"] == instance || raw_instance == "default");
					if (selected && conversation.Optional("external_conversation_id") is null) {
						selected = (string?)incoming?["sender_external_id"] == route.Optional("target_address");
					}
				}
				else {
					selected = conversation_id != "conv:owner" || sync.Contains(type) || sync.Contains(instance) || sync.Contains(raw_instance);
				}
				if (selected && turn.Plugins.IsEnabled(instance)) {
					deliveries.Add(writer.One("INSERT INTO deliveries(delivery_id,message_id,conversation_id,recipient_person_id,channel_type,channel_instance_id,target_address,status,created_at,updated_at) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,'queued',$p7,$p7) RETURNING *", Database.Id(), message_id, conversation_id, owner, type, instance, route["target_address"], db.Now));
				}
			}
			return row;
		});
		var receipt = new JsonObject { ["message_id"] = message_id, ["conversation_id"] = conversation_id, ["text"] = text, ["deliveries"] = deliveries };
		turn.Sent.Add(receipt);
		message["deliveries"] = deliveries.DeepClone();
		turn.Sink.ConversationEvent("message.created", conversation_id, new { ConversationId = conversation_id, Message = message });
		for (int i = 0; i < deliveries.Count; i++) {
			JsonObject delivery = deliveries[i]!.AsObject();
			DeliveryReceipt result;
			try {
				result = await turn.Plugins.Get(delivery.Required("channel_instance_id")).SendAsync(new() { MessageId = message_id, ConversationId = conversation_id, TargetAddress = delivery.Required("target_address"), Text = text }, token);
			}
			catch (Exception error) {
				result = new("uncertain", null, "无法确认投递结果", error.Message);
			}
			JsonObject updated = session.One("UPDATE deliveries SET status=$p1,platform_message_id=$p2,meaning=$p3,error_message=$p4,attempt_count=1,updated_at=$p5 WHERE delivery_id=$p0 RETURNING *", delivery["delivery_id"], result.Status, result.PlatformMessageId, result.Meaning, result.Error, db.Now)!;
			deliveries[i] = updated;
			turn.Sink.ConversationEvent("delivery.updated", conversation_id, updated);
		}
		turn.Sink.ConversationEvent("message.updated", conversation_id, new { ConversationId = conversation_id, MessageId = message_id, Status = "sent", Deliveries = deliveries });
		return receipt.DeepClone().AsObject();
	}

	private static string ResolveChannelInstance(PluginHost plugins, string channel_type, string channel_instance_id) {
		if (channel_instance_id == "default" && !plugins.IsEnabled(channel_instance_id)) {
			return plugins.EnabledChannels.FirstOrDefault(plugin => plugin.ChannelType == channel_type)?.ChannelId ?? channel_instance_id;
		}
		return channel_instance_id;
	}
}
