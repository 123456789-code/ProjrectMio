using System.Text.Json.Nodes;

namespace Mio.Core.Domain;

/// <summary>Web 登录账号，绑定角色权限与可选的人物档案。</summary>
public sealed record Account {
	public required string AccountId { get; init; }
	public required string Username { get; init; }
	public required byte[] PasswordHash { get; init; }
	public required byte[] PasswordSalt { get; init; }
	public required string Role { get; init; }
	public string? PersonId { get; init; }
	public long SessionEpoch { get; init; } = 1;
	public bool Disabled { get; init; }
	public required string CreatedAt { get; init; }
	public required string UpdatedAt { get; init; }
}

/// <summary>单条聊天消息，记录发送人、来源通道、正文、附件及所属隔离域。</summary>
public sealed record Message {
	public required string MessageId { get; init; }
	public required string ConversationId { get; init; }
	public required string IsolationScopeId { get; init; }
	public string? ClientMsgId { get; init; }
	public string? PlatformEventId { get; init; }
	public required string SenderKind { get; init; }
	public string? SenderPersonId { get; init; }
	public string? SenderExternalId { get; init; }
	public required string SenderDisplayName { get; init; }
	public required string SourceChannel { get; init; }
	public string ContentText { get; init; } = "";
	public JsonNode Attachments { get; init; } = new JsonArray();
	public string? ReplyToMessageId { get; init; }
	public string? TraceId { get; init; }
	public bool Consolidated { get; init; }
	public string Status { get; init; } = "sent";
	public required string CreatedAt { get; init; }
}

/// <summary>聊天附件元数据，关联落盘文件与消息。</summary>
public sealed record Attachment {
	public required string AttachmentId { get; init; }
	public string? MessageId { get; init; }
	public required string ConversationId { get; init; }
	public required string Kind { get; init; }
	public required string OriginalName { get; init; }
	public required string MimeType { get; init; }
	public long SizeBytes { get; init; }
	public required string Sha256 { get; init; }
	public string? StoragePath { get; init; }
	public string SummaryText { get; init; } = "";
	public string RetentionPolicy { get; init; } = "keep";
	public string? DeletedBlobAt { get; init; }
	public required string CreatedAt { get; init; }
}
