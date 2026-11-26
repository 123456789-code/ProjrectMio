using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mio.Core.Domain;

namespace Mio.Core.Storage;

/// <summary>待保存的上传文件包装，自动计算 SHA256 用于幂等和去重校验。</summary>
public sealed class Upload(string name, string mime_type, byte[] data) {
	public string Name { get; } = name;
	public string MimeType { get; } = mime_type;
	public byte[] Data { get; } = data;
	public string Hash { get; } = Convert.ToHexString(SHA256.HashData(data));
}

/// <summary>聊天消息与附件仓储，处理权限过滤、外部入站、分页检索及幂等发信。</summary>
public sealed class ChatRepository(Database db) {
	private const string VISIBLE = "($p0 IN ('owner','root') OR (kind='private' AND owner_person_id=$p1 AND $p0 IN ('trusted','guest')))";
	private const string MESSAGE_FIELDS = "message_id,conversation_id,client_msg_id,sender_kind,sender_person_id,sender_display_name,source_channel,content_text,attachments_json,reply_to_message_id,trace_id,status,created_at";

	public static bool CanRead(SqlSession session, string role, string? person_id, string conversation_id) {
		return session.Count("SELECT count(*) FROM conversations WHERE conversation_id=$p2 AND " + VISIBLE, role, person_id, conversation_id) != 0;
	}

	/// <summary>写入外部通道收到的消息（按平台事件 ID 去重），可选同步落盘入站附件并广播入站事件唤醒调度器。</summary>
	public Message AppendInbound(string conversation_id, string channel_type, string channel_instance_id, string external_user_id, string display_name, string text, string? platform_event_id, IReadOnlyList<Upload>? uploads = null) {
		bool created = false;
		var created_files = new List<string>();
		Message saved;
		try {
			saved = db.Write(session => {
				JsonObject? seen = session.One("SELECT * FROM messages WHERE source_channel=$p0 AND platform_event_id=$p1", channel_type, platform_event_id);
				if (seen is not null) {
					return seen.Deserialize<Message>(Database.Json)!;
				}
				JsonObject conversation = session.One("SELECT isolation_scope_id FROM conversations WHERE conversation_id=$p0", conversation_id) ?? throw DomainError.Missing();
				JsonObject? binding = session.One("SELECT person_id FROM channel_bindings WHERE channel_type=$p0 AND channel_instance_id IN ($p1,'default') AND external_user_id=$p2 AND active=1 ORDER BY (channel_instance_id=$p1) DESC LIMIT 1", channel_type, channel_instance_id, external_user_id);
				string now = db.Now;
				string message_id = Database.Id();
				var message = new Message {
					MessageId = message_id,
					ConversationId = conversation_id,
					IsolationScopeId = conversation.Required("isolation_scope_id"),
					PlatformEventId = platform_event_id,
					SenderKind = "person",
					SenderPersonId = binding?.Required("person_id"),
					SenderExternalId = external_user_id,
					SenderDisplayName = display_name,
					SourceChannel = channel_type,
					ContentText = text,
					CreatedAt = now
				};
				session.Execute("""
					INSERT INTO messages(message_id,conversation_id,isolation_scope_id,platform_event_id,sender_kind,sender_person_id,sender_external_id,sender_display_name,source_channel,content_text,attachments_json,status,created_at)
					VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9,'[]',$p10,$p11)
					""", message.MessageId, message.ConversationId, message.IsolationScopeId, message.PlatformEventId, message.SenderKind, message.SenderPersonId, message.SenderExternalId, message.SenderDisplayName, message.SourceChannel, message.ContentText, message.Status, message.CreatedAt);
				if (uploads is { Count: > 0 }) {
					JsonArray attachment_ids = SaveUploads(session, message_id, conversation_id, uploads, created_files, now);
					session.Execute("UPDATE messages SET attachments_json=$p1 WHERE message_id=$p0", message_id, attachment_ids);
				}
				created = true;
				session.Execute("UPDATE conversations SET updated_at=$p1,last_message_at=$p1 WHERE conversation_id=$p0", conversation_id, now);
				return message;
			});
		}
		catch {
			foreach (string path in created_files) {
				try {
					File.Delete(path);
				}
				catch { }
			}
			throw;
		}
		if (created) {
			db.NotifyInbound(saved, channel_instance_id);
		}
		return saved;
	}

	private JsonArray SaveUploads(SqlSession session, string message_id, string conversation_id, IReadOnlyList<Upload> uploads, List<string> created_files, string now) {
		var ids = new JsonArray();
		foreach (Upload upload in uploads) {
			string attachment_id = Database.Id();
			string path = BlobPath(attachment_id);
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			created_files.Add(path);
			File.WriteAllBytes(path, upload.Data);
			string kind = upload.MimeType is "image/png" or "image/jpeg" or "image/webp" or "image/gif" ? "image" : upload.MimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ? "audio" : "file";
			session.Execute("INSERT INTO attachments(attachment_id,message_id,conversation_id,kind,original_name,mime_type,size_bytes,sha256,storage_path,created_at) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p0,$p8)", attachment_id, message_id, conversation_id, kind, upload.Name, upload.MimeType, upload.Data.Length, upload.Hash, now);
			ids.Add(attachment_id);
		}
		return ids;
	}

	public List<JsonObject> Conversations(string role, string? person_id, bool engine_ready) {
		using SqlSession session = db.Open();
		return session.Rows("""
			SELECT c.conversation_id,c.kind,c.isolation_scope_id,
			CASE
				WHEN c.kind='private' AND $p0 IN ('owner','root') AND ($p1 IS NULL OR c.owner_person_id IS NULL OR c.owner_person_id!=$p1) AND p.display_name IS NOT NULL AND trim(p.display_name)!=''
				THEN p.display_name || ' · 私聊'
				ELSE c.title
			END AS title,
			c.channel_type,
			(c.kind='owner_unified' AND $p0='owner' OR c.kind='private' AND $p0 IN ('root','trusted','guest') AND c.owner_person_id=$p1 AND $p1 IS NOT NULL) AS can_send,
			$p2 AS mio_state,c.last_message_at,
			(SELECT content_text FROM messages m WHERE m.conversation_id=c.conversation_id ORDER BY created_at DESC,rowid DESC LIMIT 1) AS last_message_preview,
			(SELECT count(*) FROM deliveries d WHERE d.conversation_id=c.conversation_id AND status='queued') AS pending_delivery_count
			FROM conversations c
			LEFT JOIN persons p ON p.person_id=c.owner_person_id
			WHERE
			""" + VISIBLE + " ORDER BY (c.kind='private' AND c.owner_person_id=$p1 AND $p0='root') DESC,(c.kind='owner_unified') DESC,c.last_message_at DESC", role, person_id, engine_ready ? "idle" : "offline");
	}

	private static JsonObject AttachmentView(JsonObject row) {
		JsonObject view = row.SelectFields("attachment_id", "kind", "original_name", "mime_type", "size_bytes", "summary_text");
		view["url"] = "/api/attachments/" + row.Required("attachment_id");
		view["blob_available"] = row["storage_path"] is not null;
		return view;
	}

	private static JsonObject Expand(SqlSession session, JsonObject row) {
		var attachments = new JsonArray();
		foreach (JsonNode? id in row["attachments"]!.AsArray()) {
			JsonObject? attachment = session.One("SELECT * FROM attachments WHERE attachment_id=$p0 AND conversation_id=$p1", id, row["conversation_id"]);
			if (attachment is not null) {
				attachments.Add(AttachmentView(attachment));
			}
		}
		row["attachments"] = attachments;
		row["deliveries"] = new JsonArray([.. session.Rows("SELECT delivery_id,channel_type,status,platform_message_id,meaning,error_message,updated_at FROM deliveries WHERE message_id=$p0 ORDER BY rowid", row["message_id"])]);
		return row;
	}

	/// <summary>按游标分页查询或全文检索会话历史消息，并展开附件与投递状态。</summary>
	public object History(string role, string? person_id, string conversation_id, string? before, int limit, string? query) {
		using SqlSession session = db.Open();
		if (!CanRead(session, role, person_id, conversation_id)) {
			throw DomainError.Forbidden();
		}
		string search = string.IsNullOrWhiteSpace(query) ? "" : " AND (rowid IN (SELECT rowid FROM messages_fts WHERE messages_fts MATCH $p3) OR instr(content_text,$p4)>0)";
		string sql = "SELECT " + MESSAGE_FIELDS + " FROM messages WHERE conversation_id=$p0 AND ($p1 IS NULL OR (created_at,rowid)<(SELECT created_at,rowid FROM messages WHERE message_id=$p1 AND conversation_id=$p0))" + search + " ORDER BY created_at DESC,rowid DESC LIMIT $p2";
		object?[] values = search.Length == 0 ? [conversation_id, before, limit + 1] : [conversation_id, before, limit + 1, "\"" + query!.Replace("\"", "\"\"") + "\"", query];
		List<JsonObject> rows = session.Rows(sql, values);
		bool more = rows.Count > limit;
		if (more) {
			rows.RemoveAt(limit);
		}
		rows.Reverse();
		return new { Items = rows.Select(row => Expand(session, row)).ToArray(), NextCursor = more ? rows[0]["message_id"] : null, HasMore = more };
	}

	/// <summary>Web 端发消息入口：校验权限与 client_msg_id 幂等性，并保存附件到磁盘。</summary>
	public (JsonObject Message, bool Duplicate) Send(string role, string person_id, string conversation_id, string client_id, string text, string? reply, IReadOnlyList<string> references, IReadOnlyList<Upload> uploads) {
		if (!Guid.TryParse(client_id, out _) || (text.Length > 20000) || (references.Count + uploads.Count > 8) || (string.IsNullOrWhiteSpace(text) && references.Count + uploads.Count == 0)) {
			throw DomainError.Invalid("消息内容、附件数量或幂等键无效");
		}
		var created_files = new List<string>();
		try {
			return db.Write(session => {
				JsonObject conv = session.One("SELECT * FROM conversations WHERE conversation_id=$p0", conversation_id) ?? throw DomainError.Missing();
				bool allowed = role == "owner" ? conv.Required("kind") == "owner_unified" : (role is "root" or "guest" or "trusted") && conv.Required("kind") == "private" && conv.Optional("owner_person_id") == person_id;
				if (!allowed) {
					throw DomainError.Forbidden();
				}
				JsonObject? old = session.One("SELECT " + MESSAGE_FIELDS + " FROM messages WHERE conversation_id=$p0 AND client_msg_id=$p1", conversation_id, client_id);
				if (old is not null) {
					if (old.Optional("content_text") != text || old.Optional("reply_to_message_id") != reply || old.Optional("sender_person_id") != person_id || !SameAttachments(session, old, references, uploads)) {
						throw DomainError.Conflict("同一幂等键对应不同内容");
					}
					return (Expand(session, old), true);
				}
				if (reply is not null && session.Count("SELECT count(*) FROM messages WHERE message_id=$p0 AND conversation_id=$p1", reply, conversation_id) == 0) {
					throw DomainError.Invalid("被回复的消息不在此会话");
				}
				var ids = new JsonArray();
				long size = uploads.Sum(upload => (long)upload.Data.Length);
				foreach (string reference in references) {
					JsonObject file = session.One("SELECT size_bytes FROM attachments WHERE attachment_id=$p0 AND conversation_id=$p1", reference, conversation_id) ?? throw DomainError.Invalid("附件不属于该会话");
					size += (long)file["size_bytes"]!;
					ids.Add(reference);
				}
				if (size > 20 * 1024 * 1024) {
					throw DomainError.Invalid("附件总大小超过 20 MiB");
				}
				string id = Database.Id();
				session.Execute("INSERT INTO messages(message_id,conversation_id,isolation_scope_id,client_msg_id,sender_kind,sender_person_id,sender_display_name,source_channel,content_text,reply_to_message_id,created_at,status) VALUES($p0,$p1,$p2,$p3,'person',$p4,(SELECT display_name FROM persons WHERE person_id=$p4),'web',$p5,$p6,$p7,'queued')", id, conversation_id, conv["isolation_scope_id"], client_id, person_id, text, reply, db.Now);
				foreach (Upload upload in uploads) {
					string attachment_id = Database.Id();
					string path = BlobPath(attachment_id);
					Directory.CreateDirectory(Path.GetDirectoryName(path)!);
					created_files.Add(path);
					File.WriteAllBytes(path, upload.Data);
					string kind = upload.MimeType is "image/png" or "image/jpeg" or "image/webp" or "image/gif" ? "image" : "file";
					session.Execute("INSERT INTO attachments(attachment_id,message_id,conversation_id,kind,original_name,mime_type,size_bytes,sha256,storage_path,created_at) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p0,$p8)", attachment_id, id, conversation_id, kind, upload.Name, upload.MimeType, upload.Data.Length, upload.Hash, db.Now);
					ids.Add(attachment_id);
				}
				session.Execute("UPDATE messages SET attachments_json=$p1 WHERE message_id=$p0", id, ids);
				session.Execute("UPDATE conversations SET updated_at=$p1,last_message_at=$p1 WHERE conversation_id=$p0", conversation_id, db.Now);
				return (Expand(session, session.One("SELECT " + MESSAGE_FIELDS + " FROM messages WHERE message_id=$p0", id)!), false);
			});
		}
		catch {
			foreach (string path in created_files) {
				File.Delete(path);
			}
			throw;
		}
	}

	private static bool SameAttachments(SqlSession session, JsonObject message, IReadOnlyList<string> references, IReadOnlyList<Upload> uploads) {
		JsonArray ids = message["attachments"]!.AsArray();
		if (ids.Count != references.Count + uploads.Count || !ids.Take(references.Count).Select(id => (string)id!).SequenceEqual(references)) {
			return false;
		}
		for (int i = 0; i < uploads.Count; i++) {
			Upload upload = uploads[i];
			if (session.Count("SELECT count(*) FROM attachments WHERE attachment_id=$p0 AND sha256=$p1 AND original_name=$p2 AND mime_type=$p3", ids[i + references.Count], upload.Hash, upload.Name, upload.MimeType) == 0) {
				return false;
			}
		}
		return true;
	}

	public string BlobPath(string path) {
		string root = Path.GetFullPath(Path.Combine(db.DirectoryPath, "attachments"));
		string full = Path.GetFullPath(path, root);
		string relative = Path.GetRelativePath(root, full);
		if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) {
			throw DomainError.Missing();
		}
		return full;
	}
}
