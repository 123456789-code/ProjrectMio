using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Mio.Desktop.Services;

public sealed class HostConfigInfo {
	public required string ConfigPath { get; init; }
	public required string StateDirectory { get; init; }
	public required int Port { get; init; }
	public string? PublicUrl { get; init; }
	public string? TerritoryRoot { get; init; }
	public string BaseUrl => $"http://127.0.0.1:{Port}";
}

public sealed class ConversationListResponse {
	[JsonPropertyName("items")]
	public List<ConversationItem> Items { get; set; } = [];
}

public sealed class ConversationItem {
	[JsonPropertyName("conversation_id")]
	public string ConversationId { get; set; } = string.Empty;

	[JsonPropertyName("kind")]
	public string Kind { get; set; } = string.Empty;

	[JsonPropertyName("title")]
	public string Title { get; set; } = string.Empty;

	[JsonPropertyName("channel_type")]
	public string ChannelType { get; set; } = string.Empty;

	[JsonPropertyName("can_send")]
	public bool CanSend { get; set; }

	[JsonPropertyName("mio_state")]
	public string MioState { get; set; } = "idle";

	[JsonPropertyName("last_message_preview")]
	public string? LastMessagePreview { get; set; }

	[JsonPropertyName("last_message_at")]
	public DateTimeOffset? LastMessageAt { get; set; }

	[JsonPropertyName("pending_delivery_count")]
	public int PendingDeliveryCount { get; set; }
}

public sealed class MessagePageResponse {
	[JsonPropertyName("items")]
	public List<MioMessage> Items { get; set; } = [];

	[JsonPropertyName("next_cursor")]
	public string? NextCursor { get; set; }

	[JsonPropertyName("has_more")]
	public bool HasMore { get; set; }
}

public sealed class SendMessageResponse {
	[JsonPropertyName("message")]
	public MioMessage? Message { get; set; }

	[JsonPropertyName("deduplicated")]
	public bool Deduplicated { get; set; }
}

public sealed class MioMessage {
	[JsonPropertyName("message_id")]
	public string MessageId { get; set; } = string.Empty;

	[JsonPropertyName("conversation_id")]
	public string ConversationId { get; set; } = string.Empty;

	[JsonPropertyName("client_msg_id")]
	public string? ClientMsgId { get; set; }

	[JsonPropertyName("sender_kind")]
	public string SenderKind { get; set; } = string.Empty;

	[JsonPropertyName("sender_person_id")]
	public string? SenderPersonId { get; set; }

	[JsonPropertyName("sender_display_name")]
	public string SenderDisplayName { get; set; } = string.Empty;

	[JsonPropertyName("source_channel")]
	public string? SourceChannel { get; set; }

	[JsonPropertyName("content_text")]
	public string? ContentText { get; set; }

	[JsonPropertyName("attachments")]
	public List<MioAttachment> Attachments { get; set; } = [];

	[JsonPropertyName("reply_to_message_id")]
	public string? ReplyToMessageId { get; set; }

	[JsonPropertyName("trace_id")]
	public string? TraceId { get; set; }

	[JsonPropertyName("status")]
	public string Status { get; set; } = "sent";

	[JsonPropertyName("deliveries")]
	public List<MioDelivery> Deliveries { get; set; } = [];

	[JsonPropertyName("created_at")]
	public DateTimeOffset CreatedAt { get; set; }
}

public sealed class MioAttachment {
	[JsonPropertyName("attachment_id")]
	public string AttachmentId { get; set; } = string.Empty;

	[JsonPropertyName("kind")]
	public string Kind { get; set; } = "file";

	[JsonPropertyName("original_name")]
	public string OriginalName { get; set; } = string.Empty;

	[JsonPropertyName("mime_type")]
	public string? MimeType { get; set; }

	[JsonPropertyName("size_bytes")]
	public long SizeBytes { get; set; }

	[JsonPropertyName("url")]
	public string Url { get; set; } = string.Empty;

	[JsonPropertyName("blob_available")]
	public bool BlobAvailable { get; set; } = true;
}

public sealed class MioDelivery {
	[JsonPropertyName("delivery_id")]
	public string DeliveryId { get; set; } = string.Empty;

	[JsonPropertyName("channel_type")]
	public string ChannelType { get; set; } = string.Empty;

	[JsonPropertyName("status")]
	public string Status { get; set; } = string.Empty;

	[JsonPropertyName("meaning")]
	public string? Meaning { get; set; }

	[JsonPropertyName("error_message")]
	public string? ErrorMessage { get; set; }
}

public sealed class ApprovalsResponse {
	[JsonPropertyName("items")]
	public List<ApprovalItem> Items { get; set; } = [];

	[JsonPropertyName("active_auto_window")]
	public AutoApprovalWindow? ActiveAutoWindow { get; set; }
}

public sealed class ApprovalItem {
	[JsonPropertyName("approval_id")]
	public string ApprovalId { get; set; } = string.Empty;

	[JsonPropertyName("trace_id")]
	public string? TraceId { get; set; }

	[JsonPropertyName("tool_name")]
	public string ToolName { get; set; } = string.Empty;

	[JsonPropertyName("arguments")]
	public JsonNode? Arguments { get; set; }

	[JsonPropertyName("reason")]
	public string? Reason { get; set; }

	[JsonPropertyName("scope_summary")]
	public string? ScopeSummary { get; set; }

	[JsonPropertyName("status")]
	public string Status { get; set; } = "pending";

	[JsonPropertyName("created_at")]
	public DateTimeOffset CreatedAt { get; set; }

	[JsonPropertyName("expires_at")]
	public DateTimeOffset? ExpiresAt { get; set; }
}

public sealed class AutoApprovalWindow {
	[JsonPropertyName("window_id")]
	public string WindowId { get; set; } = string.Empty;

	[JsonPropertyName("scope")]
	public string Scope { get; set; } = "all_tools";

	[JsonPropertyName("reason")]
	public string? Reason { get; set; }

	[JsonPropertyName("expires_at")]
	public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class HostStatusResponse {
	[JsonPropertyName("host")]
	public HostInfo? Host { get; set; }

	[JsonPropertyName("engine")]
	public EngineInfo? Engine { get; set; }

	[JsonPropertyName("channels")]
	public List<ChannelStatusItem> Channels { get; set; } = [];

	[JsonPropertyName("queues")]
	public QueueInfo? Queues { get; set; }

	[JsonPropertyName("usage_today")]
	public UsageTodayInfo? UsageToday { get; set; }
}

public sealed class HostInfo {
	[JsonPropertyName("version")]
	public string Version { get; set; } = string.Empty;

	[JsonPropertyName("uptime_sec")]
	public long UptimeSec { get; set; }

	[JsonPropertyName("memory_mib")]
	public double MemoryMib { get; set; }
}

public sealed class EngineInfo {
	[JsonPropertyName("name")]
	public string Name { get; set; } = string.Empty;

	[JsonPropertyName("ready")]
	public bool Ready { get; set; }

	[JsonPropertyName("stage")]
	public string Stage { get; set; } = "idle";
}

public sealed class ChannelStatusItem {
	[JsonPropertyName("channel_id")]
	public string ChannelId { get; set; } = string.Empty;

	[JsonPropertyName("channel_type")]
	public string ChannelType { get; set; } = string.Empty;

	[JsonPropertyName("display_name")]
	public string DisplayName { get; set; } = string.Empty;

	[JsonPropertyName("enabled")]
	public bool Enabled { get; set; }

	[JsonPropertyName("state")]
	public string State { get; set; } = string.Empty;

	[JsonPropertyName("detail")]
	public string? Detail { get; set; }

	[JsonPropertyName("last_error")]
	public string? LastError { get; set; }
}

public sealed class QueueInfo {
	[JsonPropertyName("queued_messages")]
	public int QueuedMessages { get; set; }

	[JsonPropertyName("pending_deliveries")]
	public int PendingDeliveries { get; set; }

	[JsonPropertyName("pending_approvals")]
	public int PendingApprovals { get; set; }

	[JsonPropertyName("pending_reminders")]
	public int PendingReminders { get; set; }
}

public sealed class UsageTodayInfo {
	[JsonPropertyName("chat_calls")]
	public int ChatCalls { get; set; }

	[JsonPropertyName("memory_consolidation_calls")]
	public int MemoryConsolidationCalls { get; set; }

	[JsonPropertyName("initiative_calls")]
	public int InitiativeCalls { get; set; }
}

public sealed class TraceDetail {
	[JsonPropertyName("trace_id")]
	public string TraceId { get; set; } = string.Empty;

	[JsonPropertyName("trigger_kind")]
	public string TriggerKind { get; set; } = string.Empty;

	[JsonPropertyName("engine_name")]
	public string EngineName { get; set; } = string.Empty;

	[JsonPropertyName("started_at")]
	public DateTimeOffset StartedAt { get; set; }

	[JsonPropertyName("completed_at")]
	public DateTimeOffset? CompletedAt { get; set; }

	[JsonPropertyName("stop_reason")]
	public string? StopReason { get; set; }

	[JsonPropertyName("error_message")]
	public string? ErrorMessage { get; set; }

	[JsonPropertyName("injected_memories")]
	public List<InjectedMemoryItem> InjectedMemories { get; set; } = [];

	[JsonPropertyName("tool_calls")]
	public List<TraceToolCallItem> ToolCalls { get; set; } = [];
}

public sealed class InjectedMemoryItem {
	[JsonPropertyName("layer")]
	public string Layer { get; set; } = string.Empty;

	[JsonPropertyName("title")]
	public string Title { get; set; } = string.Empty;

	[JsonPropertyName("rendered_tier")]
	public string RenderedTier { get; set; } = string.Empty;

	[JsonPropertyName("rendered_text")]
	public string RenderedText { get; set; } = string.Empty;
}

public sealed class TraceToolCallItem {
	[JsonPropertyName("tool_name")]
	public string ToolName { get; set; } = string.Empty;

	[JsonPropertyName("arguments")]
	public JsonNode? Arguments { get; set; }

	[JsonPropertyName("duration_ms")]
	public long DurationMs { get; set; }
}

public sealed class WsEnvelope {
	[JsonPropertyName("event")]
	public string Event { get; set; } = string.Empty;

	[JsonPropertyName("timestamp")]
	public DateTimeOffset Timestamp { get; set; }

	[JsonPropertyName("data")]
	public JsonNode? Data { get; set; }
}
