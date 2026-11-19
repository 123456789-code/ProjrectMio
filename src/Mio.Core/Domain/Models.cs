using System.Text.Json.Nodes;

namespace Mio.Core.Domain;

public sealed record Person {
	public required string PersonId { get; init; }
	public required string DisplayName { get; init; }
	public string? PreferredName { get; init; }
	public string Notes { get; init; } = "";
	public string PreferredChannel { get; init; } = "web";
	public JsonNode SyncProactiveChannels { get; init; } = new JsonArray();
	public long? DailyQuotaOverride { get; init; }
	public bool? UseSharedPool { get; init; }
	public required string CreatedAt { get; init; }
	public required string UpdatedAt { get; init; }
}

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

public sealed record ChannelBinding {
	public required string BindingId { get; init; }
	public required string PersonId { get; init; }
	public required string ChannelType { get; init; }
	public string ChannelInstanceId { get; init; } = "default";
	public required string ExternalUserId { get; init; }
	public bool Verified { get; init; } = true;
	public bool Active { get; init; } = true;
	public required string CreatedAt { get; init; }
	public string? RevokedAt { get; init; }
}

public sealed record Conversation {
	public required string ConversationId { get; init; }
	public required string Kind { get; init; }
	public required string IsolationScopeId { get; init; }
	public required string Title { get; init; }
	public string? ChannelType { get; init; }
	public string? ExternalConversationId { get; init; }
	public string? OwnerPersonId { get; init; }
	public string? GroupManagerPersonId { get; init; }
	public JsonNode? QuotaPolicy { get; init; }
	public string? LastMessageAt { get; init; }
	public required string CreatedAt { get; init; }
	public required string UpdatedAt { get; init; }
}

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

public sealed record Delivery {
	public required string DeliveryId { get; init; }
	public required string MessageId { get; init; }
	public required string ConversationId { get; init; }
	public string? RecipientPersonId { get; init; }
	public required string ChannelType { get; init; }
	public string ChannelInstanceId { get; init; } = "default";
	public required string TargetAddress { get; init; }
	public required string Status { get; init; }
	public string? PlatformMessageId { get; init; }
	public string? Meaning { get; init; }
	public string? ErrorMessage { get; init; }
	public long AttemptCount { get; init; }
	public string? NextRetryAt { get; init; }
	public required string CreatedAt { get; init; }
	public required string UpdatedAt { get; init; }
}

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

public sealed record PersonaVersion {
	public long Version { get; init; }
	public required string Body { get; init; }
	public required string EditorKind { get; init; }
	public required string Reason { get; init; }
	public long? ParentVersion { get; init; }
	public required string CreatedAt { get; init; }
}

public sealed record MemoryEpisode {
	public required string EpisodeId { get; init; }
	public required string AudienceScope { get; init; }
	public JsonNode ParticipantPersonIds { get; init; } = new JsonArray();
	public required string Title { get; init; }
	public required string VividText { get; init; }
	public required string HazyText { get; init; }
	public required string FaintText { get; init; }
	public double Importance { get; init; }
	public double BaseClarity { get; init; } = 1;
	private readonly double? StoredHalfLife;

	public double HalfLifeDays {
		get => StoredHalfLife ?? (7.0 + Importance * 35.0);
		init => StoredHalfLife = value;
	}
	public long ReinforceCount { get; init; }
	public bool Pinned { get; init; }
	public bool Disabled { get; init; }
	public JsonNode SourceMessageIds { get; init; } = new JsonArray();
	public string Keywords { get; init; } = "";
	public required string OccurredAt { get; init; }
	public required string LastReinforcedAt { get; init; }
	public required string CreatedAt { get; init; }
	public required string UpdatedAt { get; init; }
}

public sealed record MemoryFact {
	public required string FactId { get; init; }
	public required string AudienceScope { get; init; }
	public string? SubjectPersonId { get; init; }
	public required string Category { get; init; }
	public required string Subject { get; init; }
	public required string Body { get; init; }
	public required string State { get; init; }
	public long Version { get; init; } = 1;
	public string? SupersedesFactId { get; init; }
	public JsonNode SourceMessageIds { get; init; } = new JsonArray();
	public required string ValidFrom { get; init; }
	public string? ValidUntil { get; init; }
	public required string CreatedAt { get; init; }
	public required string UpdatedAt { get; init; }
}

public sealed record ThoughtNote {
	public required string NoteId { get; init; }
	public required string IsolationScopeId { get; init; }
	public required string Body { get; init; }
	public required string UpdatedAt { get; init; }
	public string? ExpiresAt { get; init; }
}

public sealed record PoiItem {
	public required string PoiId { get; init; }
	public required string Title { get; init; }
	public string Description { get; init; } = "";
	public required string Status { get; init; }
	public long Priority { get; init; } = 50;
	public string Notes { get; init; } = "";
	public required string LastTouchedAt { get; init; }
	public required string CreatedAt { get; init; }
	public required string UpdatedAt { get; init; }
}

public sealed record Reminder {
	public required string ReminderId { get; init; }
	public required string Purpose { get; init; }
	public string? CreatorPersonId { get; init; }
	public string? TargetPersonId { get; init; }
	public string? TargetConversationId { get; init; }
	public required string Topic { get; init; }
	public required string DueAt { get; init; }
	public required string Status { get; init; }
	public required string CreatedAt { get; init; }
	public string? FiredAt { get; init; }
}

public sealed record InitiativeEvent {
	public required string EventId { get; init; }
	public required string TriggerKind { get; init; }
	public required string TriggeredAt { get; init; }
	public required string DecisionSummary { get; init; }
	public required string ActionTaken { get; init; }
	public string? SkipReason { get; init; }
	public string? TargetPersonId { get; init; }
	public JsonNode DeliveryIds { get; init; } = new JsonArray();
	public string? TraceId { get; init; }
}

public sealed record TurnTrace {
	public required string TraceId { get; init; }
	public string? ConversationId { get; init; }
	public required string IsolationScopeId { get; init; }
	public required string TriggerKind { get; init; }
	public required string StartedAt { get; init; }
	public string? CompletedAt { get; init; }
	public required string EngineName { get; init; }
	public string? SessionId { get; init; }
	public required JsonNode ModelInput { get; init; }
	public required JsonNode InjectedMemories { get; init; }
	public required JsonNode MountedTools { get; init; }
	public JsonNode ToolCalls { get; init; } = new JsonArray();
	public JsonNode OutputMessages { get; init; } = new JsonArray();
	public string? StopReason { get; init; }
	public string? ErrorMessage { get; init; }
}

public sealed record AutoApprovalWindow {
	public required string WindowId { get; init; }
	public required string CreatedByAccountId { get; init; }
	public required string Scope { get; init; }
	public required string Reason { get; init; }
	public required string StartsAt { get; init; }
	public required string ExpiresAt { get; init; }
	public string? RevokedAt { get; init; }
}

public sealed record Approval {
	public required string ApprovalId { get; init; }
	public string? TraceId { get; init; }
	public required string ToolName { get; init; }
	public required JsonNode Arguments { get; init; }
	public required string Reason { get; init; }
	public required string ScopeSummary { get; init; }
	public required string Status { get; init; }
	public string? ResolvedByAccountId { get; init; }
	public string? AutoWindowId { get; init; }
	public required string CreatedAt { get; init; }
	public required string ExpiresAt { get; init; }
	public string? ResolvedAt { get; init; }
}

public sealed record UsageRecord {
	public long RecordId { get; init; }
	public required string DayKey { get; init; }
	public required string Category { get; init; }
	public string? PersonId { get; init; }
	public string? ConversationId { get; init; }
	public string? RoleAtCall { get; init; }
	public bool CountedInSharedPool { get; init; }
	public required string CreatedAt { get; init; }
}

public sealed record ConfigEntry {
	public required string Key { get; init; }
	public JsonNode? Value { get; init; }
	public required string UpdatedAt { get; init; }
}
