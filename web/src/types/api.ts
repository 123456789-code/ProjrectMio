export type UserRole = 'root' | 'owner' | 'trusted' | 'guest';

export type MioState = 'idle' | 'thinking' | 'tool_running' | 'waiting_approval' | 'offline';

export interface ApiErrorBody {
  error?: {
    code: string;
    message: string;
    details?: unknown;
  };
}

export interface BootstrapStatus {
  has_root: boolean;
  has_owner: boolean;
  public_mode: boolean;
}

export interface ActiveAutoApprovalSummary {
  window_id: string;
  scope: 'all_tools' | 'territory_external_readonly' | string;
  expires_at: string;
  reason?: string;
  starts_at?: string;
  created_by_username?: string | null;
}

export interface MeProfile {
  account_id: string;
  username: string;
  role: UserRole;
  person_id: string | null;
  display_name: string | null;
  preferred_name: string | null;
  unread_approvals: number;
  active_auto_approval: ActiveAutoApprovalSummary | null;
}

export interface ConversationItem {
  conversation_id: string;
  kind: 'owner_unified' | 'direct' | 'group' | string;
  isolation_scope_id: string;
  title: string;
  channel_type: string;
  can_send: boolean;
  mio_state: MioState;
  last_message_preview: string | null;
  last_message_at: string | null;
  pending_delivery_count: number;
}

export interface AttachmentItem {
  attachment_id: string;
  kind: 'image' | 'file' | string;
  original_name: string;
  mime_type: string;
  size_bytes: number;
  url: string;
  blob_available: boolean;
  summary_text?: string | null;
}

export interface DeliveryItem {
  delivery_id: string;
  message_id?: string;
  conversation_id?: string;
  channel_type: string;
  channel_instance_id?: string;
  target_address?: string;
  status: 'accepted' | 'failed' | 'queued' | 'uncertain' | string;
  platform_message_id?: string | null;
  meaning?: string | null;
  error_message?: string | null;
  attempt_count?: number;
  updated_at: string;
}

export interface ChatMessage {
  message_id: string;
  conversation_id: string;
  client_msg_id: string | null;
  sender_kind: 'person' | 'mio' | 'system' | string;
  sender_person_id: string | null;
  sender_display_name: string | null;
  source_channel: string;
  content_text: string;
  attachments: AttachmentItem[];
  reply_to_message_id: string | null;
  trace_id: string | null;
  status: 'sending' | 'sent' | 'queued' | 'failed' | string;
  deliveries: DeliveryItem[];
  created_at: string;
  // Client-only retry state
  _localError?: string;
  _retryFiles?: File[];
}

export interface CursorPage<T> {
  items: T[];
  next_cursor: string | null;
  has_more: boolean;
}

export interface TraceSummary {
  trace_id: string;
  conversation_id: string;
  trigger_kind: string;
  started_at: string;
  completed_at: string | null;
  engine_name: string;
  stop_reason: string | null;
  tool_call_count: number;
  injected_memory_count: number;
  error_message: string | null;
  has_unsent_text?: boolean | number;
}

export interface InjectedMemoryItem {
  layer: string;
  id: string;
  title?: string;
  subject?: string;
  clarity?: number;
  rendered_tier?: string;
  rendered_text: string;
}

export interface TraceToolCall {
  tool_name: string;
  arguments: unknown;
  result: unknown;
  duration_ms?: number;
}

export interface TraceDetail {
  trace_id: string;
  conversation_id: string;
  isolation_scope_id: string;
  trigger_kind: string;
  started_at: string;
  completed_at: string | null;
  engine_name: string;
  session_id: string | null;
  model_input: {
    persona_version?: number;
    context_header?: string;
    recent_window?: unknown[];
    prompt_parts?: unknown[];
    [key: string]: unknown;
  } | null;
  injected_memories: InjectedMemoryItem[];
  mounted_tools: string[];
  tool_calls: TraceToolCall[];
  output_messages: string[];
  stop_reason: string | null;
  error_message: string | null;
  unsent_text?: string | null;
}

export interface ToolCatalogItem {
  name: string;
  provider: string;
  category: string;
  enabled: boolean;
  description: string;
  input_schema?: unknown;
  constraints?: string[];
}

export interface MemoryEpisode {
  episode_id: string;
  audience_scope: string;
  title: string;
  vivid_text: string;
  hazy_text: string;
  faint_text: string;
  importance: number;
  current_clarity: number;
  current_tier: 'vivid' | 'hazy' | 'faint' | 'faded' | string;
  half_life_days: number;
  reinforce_count: number;
  pinned: boolean | number;
  disabled: boolean | number;
  source_message_ids?: string[];
  occurred_at: string;
  last_reinforced_at: string | null;
}

export interface MemoryFact {
  fact_id: string;
  audience_scope: string;
  category: string;
  subject: string;
  body: string;
  state: 'active' | 'superseded' | 'disabled' | string;
  version: number;
  supersedes_fact_id: string | null;
  source_message_ids?: string[];
  valid_from: string | null;
  valid_until: string | null;
  updated_at: string;
}

export interface PersonaCurrent {
  current_version: number;
  body: string;
  editor_kind: string | null;
  editor_username?: string | null;
  reason: string | null;
  updated_at: string | null;
  has_reference_image: boolean;
  reference_image_url: string | null;
}

export interface PersonaVersion {
  version: number;
  body: string;
  editor_kind: string;
  editor_username?: string | null;
  reason: string;
  parent_version: number | null;
  created_at: string;
}

export interface PoiItem {
  poi_id: string;
  title: string;
  description: string;
  status: 'active' | 'paused' | 'archived' | string;
  priority: number;
  notes: string;
  created_at?: string;
  updated_at?: string;
  last_touched_at?: string;
}

export interface InitiativeEventItem {
  event_id: string;
  trigger_kind: string;
  triggered_at: string;
  decision_summary: string;
  action_taken: string | null;
  skip_reason: string | null;
  target_person_id: string | null;
  delivery_ids?: string[];
  trace_id: string | null;
}

export interface ReminderItem {
  reminder_id: string;
  topic: string;
  due_at: string;
  status: string;
  conversation_id?: string | null;
  created_at?: string;
}

export interface AuditLogItem {
  audit_id?: string;
  actor_kind?: string;
  actor_username?: string | null;
  actor_role?: string | null;
  action: string;
  target_type?: string | null;
  target_id?: string | null;
  summary: string;
  detail?: unknown;
  created_at: string;
}

export interface ApprovalItem {
  approval_id: string;
  trace_id: string | null;
  tool_name: string;
  arguments: unknown;
  reason: string;
  scope_summary: string;
  status: 'pending' | 'approved' | 'denied' | 'auto_approved' | 'expired' | string;
  created_at: string;
  expires_at: string;
  resolved_at: string | null;
  resolved_by_username?: string | null;
  auto_window_id: string | null;
}

export interface ChannelStatusItem {
  channel_id: string;
  channel_type: string;
  display_name: string;
  enabled: boolean;
  state: 'connected' | 'reconnecting' | 'offline' | 'disabled' | string;
  detail: string | null;
  connected_at: string | null;
  last_error: string | null;
}

export interface SystemStatusSnapshot {
  host: {
    version: string;
    platform: string;
    pid: number;
    uptime_sec: number;
    memory_mib: number;
    dotnet_version: string;
    remote_proxy_mode: boolean;
  };
  engine: {
    name: string;
    ready: boolean;
    active_scopes: number;
    stage: string;
    since: string;
  };
  channels: ChannelStatusItem[];
  queues: {
    queued_messages: number;
    pending_deliveries: number;
    pending_approvals: number;
    pending_reminders: number;
  };
  usage_today: {
    day_key: string;
    chat_calls: number;
    memory_consolidation_calls: number;
    memory_consolidation_cap: number;
    initiative_calls: number;
    reminder_calls: number;
    guest_shared_used: number;
    guest_shared_cap: number;
  };
  storage: {
    db_bytes: number;
    attachments_bytes: number;
    attachments_warn_bytes: number;
  };
}

export interface RuntimeConfigData {
  initiative: {
    enabled: boolean;
    active_start: string;
    active_end: string;
    min_interval_minutes: number;
    max_interval_minutes: number;
    min_idle_minutes: number;
    unreplied_soft_limit: number;
    unreplied_cooldown_minutes: number;
    quiet_until: string | null;
  };
  memory: {
    consolidation_enabled: boolean;
    idle_seconds: number;
    batch_size: number;
    daily_consolidation_cap: number;
    vivid_threshold: number;
    hazy_threshold: number;
    faint_threshold: number;
  };
  chat: {
    debounce_ms: number;
    max_debounce_ms: number;
    recent_window_size: number;
  };
  quotas: {
    guest_per_person_daily: number;
    guest_shared_pool_daily: number;
  };
  storage: {
    attachments_warn_mib: number;
    external_cache_days: number;
  };
  plugins: {
    web_search: boolean;
    python_exec: boolean;
    documents: boolean;
    shell_exec: boolean;
  };
}

export interface AdminAccount {
  account_id: string;
  username: string;
  role: UserRole;
  person_id: string | null;
  session_epoch: number;
  disabled: boolean | number;
  created_at: string;
  updated_at: string;
}

export interface AdminPerson {
  person_id: string;
  display_name: string;
  preferred_name: string | null;
  notes: string | null;
  preferred_channel: string | null;
  sync_proactive_channels?: string[];
  daily_quota_override: number | null;
  use_shared_pool: boolean | number;
  created_at?: string;
  updated_at?: string;
}

export interface AdminBinding {
  binding_id: string;
  person_id: string;
  channel_type: string;
  channel_instance_id: string;
  external_user_id: string;
  revoked_at?: string | null;
  created_at: string;
}

export interface AdminGroup {
  conversation_id: string;
  title: string;
  channel_type: string;
  external_conversation_id: string;
  group_manager_person_id: string | null;
  quota_policy?: unknown;
  created_at: string;
  updated_at: string;
}

export interface AdminOverview {
  accounts: AdminAccount[];
  persons: AdminPerson[];
  bindings: AdminBinding[];
  groups: AdminGroup[];
}

export interface MioUnsentEvent {
  conversation_id: string;
  trace_id: string;
  trigger_kind: string;
  stop_reason?: string;
  text: string;
  preview: string;
  length: number;
  timestamp: string;
}

export interface WsEnvelope {
  event: string;
  timestamp: string;
  data: Record<string, unknown>;
}
