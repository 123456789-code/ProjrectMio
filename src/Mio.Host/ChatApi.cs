using System.Text.Json.Nodes;
using Microsoft.Net.Http.Headers;
using Mio.Core.Chat;
using Mio.Core.Domain;
using Mio.Core.Engine;
using Mio.Core.Storage;

namespace Mio.Host;

/// <summary>聊天 REST 接口，提供会话列表、历史消息分页查询、发消息（含附件上传）及附件下载。</summary>
internal static class ChatApi {
	/// <summary>挂载聊天和附件相关的路由。</summary>
	public static void Map(RouteGroupBuilder api) {
		api.MapGet("/conversations", (HttpContext ctx, ChatRepository chat, IEngineControl engine) => new { Items = chat.Conversations(ctx.Role(), ctx.PersonId(), engine.Ready) });
		api.MapGet("/conversations/{conversation_id}/messages", (HttpContext ctx, string conversation_id, string? before, int? limit, string? q, ChatRepository chat) => chat.History(ctx.Role(), ctx.PersonId(), conversation_id, before, Math.Clamp(limit ?? 50, 1, 100), q));
		api.MapPost("/conversations/{conversation_id}/messages", SendAsync);
		api.MapGet("/attachments/{attachment_id}", (HttpContext ctx, string attachment_id, Database db, ChatRepository chat) => {
			using SqlSession session = db.Open();
			JsonObject file = session.One("SELECT * FROM attachments WHERE attachment_id=$p0", attachment_id) ?? throw DomainError.Missing();
			if (!ChatRepository.CanRead(session, ctx.Role(), ctx.PersonId(), file.Required("conversation_id"))) {
				throw DomainError.Forbidden();
			}
			string? path = file.Optional("storage_path");
			if (path is null || !File.Exists(chat.BlobPath(path))) {
				throw new DomainError(410, "BLOB_GONE", "原件已清理");
			}
			string name = file.Required("original_name");
			if (file.Required("kind") == "image") {
				var inline = new ContentDispositionHeaderValue("inline");
				inline.SetHttpFileName(name);
				ctx.Response.Headers.ContentDisposition = inline.ToString();
				return Results.File(chat.BlobPath(path), file.Required("mime_type"));
			}
			return Results.File(chat.BlobPath(path), file.Required("mime_type"), name);
		});
	}

	/// <summary>接收 JSON 或 multipart 表单发信请求，落库并广播后送入调度队列。</summary>
	private static async Task<IResult> SendAsync(HttpContext ctx, string conversation_id, ChatRepository chat, SocketHub hub, ChatOrchestrator orchestrator) {
		var uploads = new List<Upload>();
		string[] references = [];
		string client_id;
		string text;
		string? reply;
		if (ctx.Request.HasFormContentType) {
			IFormCollection form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
			client_id = form["client_msg_id"].ToString();
			text = form["text"].ToString();
			reply = form["reply_to_message_id"].FirstOrDefault();
			if (form.Files.Count > 8 || form.Files.Sum(file => file.Length) > 20 * 1024 * 1024) {
				throw DomainError.Invalid("超出附件大小或数量限制");
			}
			foreach (IFormFile file in form.Files.GetFiles("files")) {
				using var stream = new MemoryStream();
				await file.CopyToAsync(stream, ctx.RequestAborted);
				byte[] bytes = stream.ToArray();
				uploads.Add(new(Path.GetFileName(file.FileName), Mime(bytes, file.ContentType), bytes));
			}
		}
		else {
			if (!ctx.Request.HasJsonContentType()) {
				throw new DomainError(415, "UNSUPPORTED_MEDIA_TYPE", "需要 JSON 或表单");
			}
			JsonObject body = await ctx.Request.ReadFromJsonAsync<JsonObject>(ctx.RequestAborted) ?? throw DomainError.Invalid("需要消息正文");
			client_id = body.Required("client_msg_id");
			text = body.Optional("text") ?? "";
			reply = body.Optional("reply_to_message_id");
			references = body.Strings("attachment_ids");
		}
		(JsonObject message, bool duplicate) = chat.Send(ctx.Role(), ctx.PersonId() ?? throw DomainError.Forbidden(), conversation_id, client_id, text, reply, references, uploads);
		if (!duplicate) {
			hub.ConversationEvent("message.created", conversation_id, new { ConversationId = conversation_id, Message = message });
			orchestrator.Enqueue(message);
		}
		return Results.Json(new { Message = message, Deduplicated = duplicate }, statusCode: duplicate ? 200 : 202);
	}

	private static string Mime(ReadOnlySpan<byte> bytes, string declared) {
		if (bytes.StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10])) {
			return "image/png";
		}
		if (bytes.StartsWith((ReadOnlySpan<byte>)[255, 216, 255])) {
			return "image/jpeg";
		}
		if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)) {
			return "image/gif";
		}
		if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)) {
			return "image/webp";
		}
		return string.IsNullOrWhiteSpace(declared) || declared.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? "application/octet-stream" : declared;
	}
}
