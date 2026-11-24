import type {
  AdminOverview,
  ApiErrorBody,
  ApprovalItem,
  ActiveAutoApprovalSummary,
  AuditLogItem,
  BootstrapStatus,
  ChannelStatusItem,
  ChatMessage,
  ConversationItem,
  CursorPage,
  DeliveryItem,
  InitiativeEventItem,
  MeProfile,
  MemoryEpisode,
  MemoryFact,
  PersonaCurrent,
  PersonaVersion,
  PoiItem,
  ReminderItem,
  RuntimeConfigData,
  SystemStatusSnapshot,
  ToolCatalogItem,
  TraceDetail,
  TraceSummary,
} from '../types/api';

export class ApiError extends Error {
  status: number;
  code: string;
  details: unknown;

  constructor(status: number, code: string, message: string, details?: unknown) {
    super(message);
    this.status = status;
    this.code = code;
    this.details = details;
  }
}

let onUnauthorized: (() => void) | null = null;

export function setUnauthorizedHandler(handler: (() => void) | null) {
  onUnauthorized = handler;
}

async function request<T>(path: string, init: RequestInit = {}, skipAuthRedirect = false): Promise<T> {
  const headers = new Headers(init.headers);
  if (init.body && !(init.body instanceof FormData) && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }

  const res = await fetch(path, {
    credentials: 'same-origin',
    ...init,
    headers,
  });

  if (res.status === 204) {
    return undefined as T;
  }

  const text = await res.text();
  let json: unknown = null;
  if (text) {
    try {
      json = JSON.parse(text);
    } catch {
      json = null;
    }
  }

  if (!res.ok) {
    const errBody = json as ApiErrorBody | null;
    const code = errBody?.error?.code || `HTTP_${res.status}`;
    const msg = errBody?.error?.message || `请求失败 (${res.status})`;
    if (res.status === 401 && !skipAuthRedirect && onUnauthorized) {
      onUnauthorized();
    }
    throw new ApiError(res.status, code, msg, errBody?.error?.details);
  }

  return json as T;
}

function qs(params: Record<string, string | number | boolean | null | undefined>): string {
  const sp = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) {
    if (v !== undefined && v !== null && v !== '') {
      sp.set(k, String(v));
    }
  }
  const s = sp.toString();
  return s ? `?${s}` : '';
}

export const api = {
  // Auth
  bootstrapStatus: () => request<BootstrapStatus>('/api/auth/bootstrap-status', {}, true),
  me: () => request<MeProfile>('/api/auth/me', {}, true),
  login: (username: string, password: string) =>
    request<MeProfile>(
      '/api/auth/login',
      { method: 'POST', body: JSON.stringify({ username, password }) },
      true,
    ),
  logout: () => request<void>('/api/auth/logout', { method: 'POST' }, true),

  // Chat
  conversations: () => request<{ items: ConversationItem[] }>('/api/conversations'),
  messages: (conversationId: string, params?: { before?: string; limit?: number; q?: string }) =>
    request<CursorPage<ChatMessage>>(
      `/api/conversations/${encodeURIComponent(conversationId)}/messages${qs(params || {})}`,
    ),
  sendMessage: (
    conversationId: string,
    payload: {
      clientMsgId: string;
      text: string;
      replyToMessageId?: string | null;
      files?: File[];
    },
  ) => {
    const url = `/api/conversations/${encodeURIComponent(conversationId)}/messages`;
    if (payload.files && payload.files.length > 0) {
      const fd = new FormData();
      fd.set('client_msg_id', payload.clientMsgId);
      if (payload.text) fd.set('text', payload.text);
      if (payload.replyToMessageId) fd.set('reply_to_message_id', payload.replyToMessageId);
      for (const file of payload.files) {
        fd.append('files', file, file.name);
      }
      return request<{ message: ChatMessage; deduplicated: boolean }>(url, {
        method: 'POST',
        body: fd,
      });
    }
    return request<{ message: ChatMessage; deduplicated: boolean }>(url, {
      method: 'POST',
      body: JSON.stringify({
        client_msg_id: payload.clientMsgId,
        text: payload.text,
        reply_to_message_id: payload.replyToMessageId || null,
      }),
    });
  },

  // Observatory: Traces & Tools
  traces: (params?: { conversation_id?: string; limit?: number; before?: string }) =>
    request<CursorPage<TraceSummary>>(`/api/traces${qs(params || {})}`),
  traceDetail: (traceId: string) => request<TraceDetail>(`/api/traces/${encodeURIComponent(traceId)}`),
  tools: () => request<{ items: ToolCatalogItem[] }>('/api/tools'),

  // Observatory: Memory
  episodes: (params?: { scope?: string; include_disabled?: boolean; q?: string; limit?: number }) =>
    request<{ items: MemoryEpisode[] }>(`/api/memory/episodes${qs(params || {})}`),
  patchEpisode: (
    episodeId: string,
    patch: Partial<{
      pinned: boolean;
      disabled: boolean;
      vivid_text: string;
      hazy_text: string;
      faint_text: string;
      importance: number;
    }>,
  ) =>
    request<MemoryEpisode>(`/api/memory/episodes/${encodeURIComponent(episodeId)}`, {
      method: 'PATCH',
      body: JSON.stringify(patch),
    }),
  consolidateNow: (force = false) =>
    request<{ triggered: boolean; processed_messages: number }>('/api/memory/consolidate-now', {
      method: 'POST',
      body: JSON.stringify({ force }),
    }),
  facts: (params?: { scope?: string; include_inactive?: boolean }) =>
    request<{ items: MemoryFact[] }>(`/api/memory/facts${qs(params || {})}`),
  patchFact: (factId: string, patch: Partial<{ body: string; state: 'active' | 'disabled' }>) =>
    request<MemoryFact>(`/api/memory/facts/${encodeURIComponent(factId)}`, {
      method: 'PATCH',
      body: JSON.stringify(patch),
    }),

  // Observatory: Persona
  persona: () => request<PersonaCurrent>('/api/persona'),
  personaVersions: () => request<{ items: PersonaVersion[] }>('/api/persona/versions'),
  updatePersona: (body: string, reason: string) =>
    request<PersonaVersion>('/api/persona', {
      method: 'PUT',
      body: JSON.stringify({ body, reason }),
    }),
  rollbackPersona: (target_version: number, reason: string) =>
    request<PersonaVersion>('/api/persona/rollback', {
      method: 'POST',
      body: JSON.stringify({ target_version, reason }),
    }),

  // Observatory: Initiative & Reminders & Audit
  pois: (include_archived = false) =>
    request<{ items: PoiItem[] }>(`/api/initiative/poi${qs({ include_archived })}`),
  createPoi: (payload: { title: string; description?: string; status?: string; priority?: number; notes?: string }) =>
    request<PoiItem>('/api/initiative/poi', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),
  patchPoi: (
    poiId: string,
    patch: Partial<{ title: string; description: string; status: string; priority: number; notes: string }>,
  ) =>
    request<PoiItem>(`/api/initiative/poi/${encodeURIComponent(poiId)}`, {
      method: 'PATCH',
      body: JSON.stringify(patch),
    }),
  deletePoi: (poiId: string) =>
    request<void>(`/api/initiative/poi/${encodeURIComponent(poiId)}`, { method: 'DELETE' }),
  initiativeEvents: (limit = 50) =>
    request<{ items: InitiativeEventItem[] }>(`/api/initiative/events${qs({ limit })}`),
  triggerInitiative: () =>
    request<{ event_id: string; trace_id: string | null }>('/api/initiative/trigger-now', { method: 'POST' }),
  reminders: (status?: string) =>
    request<{ items: ReminderItem[] }>(`/api/reminders${qs({ status })}`),
  cancelReminder: (reminderId: string) =>
    request<void>(`/api/reminders/${encodeURIComponent(reminderId)}`, { method: 'DELETE' }),
  auditLogs: (params?: { actor?: string; action?: string; target_type?: string; limit?: number }) =>
    request<{ items: AuditLogItem[] }>(`/api/audit-logs${qs(params || {})}`),

  // Approvals
  approvals: (params?: { status?: string; limit?: number }) =>
    request<{ items: ApprovalItem[]; active_auto_window: ActiveAutoApprovalSummary | null }>(
      `/api/approvals${qs(params || {})}`,
    ),
  resolveApproval: (approvalId: string, decision: 'approve' | 'deny') =>
    request<ApprovalItem>(`/api/approvals/${encodeURIComponent(approvalId)}/resolve`, {
      method: 'POST',
      body: JSON.stringify({ decision }),
    }),
  autoWindow: () =>
    request<{ active_window: ActiveAutoApprovalSummary | null; history: ActiveAutoApprovalSummary[] }>(
      '/api/approvals/auto-window',
    ),
  openAutoWindow: (duration_minutes: number, scope: string, reason: string) =>
    request<ActiveAutoApprovalSummary>('/api/approvals/auto-window', {
      method: 'POST',
      body: JSON.stringify({ duration_minutes, scope, reason }),
    }),
  revokeAutoWindow: () => request<void>('/api/approvals/auto-window', { method: 'DELETE' }),

  // System & Control
  status: () => request<SystemStatusSnapshot>('/api/status'),
  config: () => request<RuntimeConfigData>('/api/config'),
  patchConfig: (patch: Partial<RuntimeConfigData>) =>
    request<RuntimeConfigData>('/api/config', {
      method: 'PATCH',
      body: JSON.stringify(patch),
    }),
  channels: () => request<{ items: ChannelStatusItem[] }>('/api/channels'),
  toggleChannel: (channelId: string, enabled: boolean) =>
    request<ChannelStatusItem>(`/api/channels/${encodeURIComponent(channelId)}/toggle`, {
      method: 'POST',
      body: JSON.stringify({ enabled }),
    }),
  reconnectChannel: (channelId: string) =>
    request<ChannelStatusItem>(`/api/channels/${encodeURIComponent(channelId)}/reconnect`, {
      method: 'POST',
    }),
  deliveries: (params?: { status?: string; limit?: number }) =>
    request<{ items: DeliveryItem[] }>(`/api/deliveries${qs(params || {})}`),
  retryDelivery: (deliveryId: string) =>
    request<DeliveryItem>(`/api/deliveries/${encodeURIComponent(deliveryId)}/retry`, { method: 'POST' }),
  restartKernel: () => request<void>('/api/control/restart-kernel', { method: 'POST' }),
  restartHost: () => request<void>('/api/control/restart-host', { method: 'POST' }),
  logs: (lines = 200) => request<{ source: string; lines: string[] }>(`/api/logs${qs({ source: 'host', lines })}`),

  // Root Admin
  adminOverview: () => request<AdminOverview>('/api/admin/overview'),
  createAccount: (payload: {
    username: string;
    password: string;
    role: string;
    display_name: string;
    preferred_name?: string;
    person_id?: string | null;
  }) => request<unknown>('/api/admin/accounts', { method: 'POST', body: JSON.stringify(payload) }),
  patchAccount: (
    accountId: string,
    patch: Partial<{ password: string; role: string; disabled: boolean }>,
  ) =>
    request<unknown>(`/api/admin/accounts/${encodeURIComponent(accountId)}`, {
      method: 'PATCH',
      body: JSON.stringify(patch),
    }),
  patchPerson: (
    personId: string,
    patch: Partial<{
      display_name: string;
      preferred_name: string | null;
      notes: string | null;
      preferred_channel: string | null;
      sync_proactive_channels: string[];
      daily_quota_override: number | null;
      use_shared_pool: boolean;
    }>,
  ) =>
    request<unknown>(`/api/admin/persons/${encodeURIComponent(personId)}`, {
      method: 'PATCH',
      body: JSON.stringify(patch),
    }),
  createBinding: (payload: {
    person_id: string;
    channel_type: string;
    channel_instance_id: string;
    external_user_id: string;
  }) => request<unknown>('/api/admin/bindings', { method: 'POST', body: JSON.stringify(payload) }),
  revokeBinding: (bindingId: string) =>
    request<void>(`/api/admin/bindings/${encodeURIComponent(bindingId)}`, { method: 'DELETE' }),
  createGroup: (payload: {
    title: string;
    channel_type: string;
    external_conversation_id: string;
    group_manager_person_id?: string | null;
    quota_policy?: unknown;
  }) => request<unknown>('/api/admin/groups', { method: 'POST', body: JSON.stringify(payload) }),
  patchGroup: (
    conversationId: string,
    patch: Partial<{ title: string; group_manager_person_id: string | null; quota_policy: unknown }>,
  ) =>
    request<unknown>(`/api/admin/groups/${encodeURIComponent(conversationId)}`, {
      method: 'PATCH',
      body: JSON.stringify(patch),
    }),
};
