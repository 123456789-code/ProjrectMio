# ProjectMio 前后端接口契约（API Contract v1）

> 本文档是 **Opus（前端）** 与 **GPT-6.2-Astra（后端）** 的唯一对接契约。
> 任何接口路径、字段名、枚举值、WebSocket 事件类型均须严格遵守本契约；如需变更，须先经总协调者更新本文件。

---

## 1. 通用约定

- **协议与路径**：所有 API 挂载在 `/api/...`，实时事件流挂载在 `/api/ws`（WebSocket，自动随页面协议走 `ws://` 或 `wss://`）。
- **JSON 字段风格**：统一使用 **`snake_case`**（例如 `person_id`、`created_at`、`client_msg_id`）。
- **时间格式**：统一使用 ISO 8601 UTC 字符串（如 `"2026-11-19T13:15:00Z"`），前端按浏览器本地时区展示。
- **鉴权方式**：
  - 登录成功后由后端签发 `HttpOnly`、`SameSite=Lax` Cookie（`mio_session`），作用域 `/`（以便同时覆盖 `/api/*` 与 `/api/ws`）。
  - 所有非 `GET/HEAD/OPTIONS` 请求必须携带合法同源 `Origin` 头（浏览器 `fetch` 自动发送）。
  - 未登录或会话失效统一返回 `401`；权限不足返回 `403`。
- **统一错误体**：
  ```json
  {
    "error": {
      "code": "INVALID_ARGUMENT",
      "message": "面向用户展示的中文错误说明",
      "details": null
    }
  }
  ```
- **分页格式（游标分页）**：
  ```json
  {
    "items": [],
    "next_cursor": "opaque-string-or-null",
    "has_more": false
  }
  ```
- **角色枚举（`role`）**：`root` | `owner` | `trusted` | `guest`

---

## 2. 认证与初始化（Auth）

### `GET /api/auth/bootstrap-status`（公开）
检查系统是否已完成首次初始化（`root` 与 `owner` 是否已创建）。
```json
{
  "has_root": true,
  "has_owner": true,
  "public_mode": false
}
```

### `POST /api/auth/login`（公开）
请求：
```json
{
  "username": "wang",
  "password": "your-password"
}
```
响应 `200`：
```json
{
  "account_id": "acc-uuid",
  "username": "wang",
  "role": "owner",
  "person_id": "person-uuid-or-null",
  "display_name": "Wang",
  "preferred_name": "你"
}
```

### `POST /api/auth/logout`（已登录）
响应 `204 No Content`，清除 Cookie。

### `GET /api/auth/me`（已登录）
响应 `200`：同 `/api/auth/login` 返回体，附带：
```json
{
  "account_id": "acc-uuid",
  "username": "wang",
  "role": "owner",
  "person_id": "person-uuid",
  "display_name": "Wang",
  "preferred_name": "你",
  "unread_approvals": 1,
  "active_auto_approval": {
    "window_id": "win-uuid",
    "scope": "territory_external_readonly",
    "expires_at": "2026-11-19T14:15:00Z"
  }
}
```

### `POST /api/auth/tray-ticket`（仅本机 `127.0.0.1` + `X-Mio-Tray-Secret` 头，公网 403）
供 `Mio.Tray` 申请 2 分钟一次性登录链接，默认以 `owner` 登录：
```json
{ "login_url": "http://127.0.0.1:18765/api/auth/ticket/<hex>" }
```

### `GET /api/auth/ticket/{ticket}`（仅本机，公网 403）
核销一次性票据，写会话 Cookie 并 `302 Redirect` 到 `/`。

---

## 3. 会话、消息与附件（Chat）

### `GET /api/conversations`（已登录；`root` 仅看元数据或返回空列表）
返回当前账号可见的会话列表：
- `owner`：首项永远是统一主线流 `conv:owner`（`kind: "owner_unified"`），同时可见各群聊及其他私聊的归档列表（可筛选只读查看）；
- `trusted` / `guest`：仅返回自己与澪的私聊会话。

响应 `200`：
```json
{
  "items": [
    {
      "conversation_id": "conv:owner",
      "kind": "owner_unified",
      "isolation_scope_id": "scope:owner",
      "title": "御坂澪",
      "channel_type": "unified",
      "can_send": true,
      "mio_state": "idle",
      "last_message_preview": "刚发现那个脚本里少算了一帧！",
      "last_message_at": "2026-11-19T13:10:00Z",
      "pending_delivery_count": 0
    }
  ]
}
```
> `mio_state`：`idle` | `thinking` | `tool_running` | `waiting_approval` | `offline`

### `GET /api/conversations/{conversation_id}/messages`（已登录且对该会话有权限）
查询参数：`before`（游标 `message_id`）、`limit`（默认 `50`，最大 `100`）、`q`（可选关键词搜索）。

响应 `200`（按时间升序返回该页消息）：
```json
{
  "items": [
    {
      "message_id": "msg-uuid",
      "conversation_id": "conv:owner",
      "client_msg_id": "client-uuid-or-null",
      "sender_kind": "person",
      "sender_person_id": "person-uuid",
      "sender_display_name": "Wang",
      "source_channel": "qq",
      "content_text": "今天又走那条路了。",
      "attachments": [
        {
          "attachment_id": "att-uuid",
          "kind": "image",
          "original_name": "bridge.jpg",
          "mime_type": "image/jpeg",
          "size_bytes": 182400,
          "url": "/api/attachments/att-uuid",
          "blob_available": true,
          "summary_text": ""
        }
      ],
      "reply_to_message_id": null,
      "trace_id": null,
      "status": "sent",
      "deliveries": [
        {
          "delivery_id": "del-uuid",
          "channel_type": "qq",
          "status": "accepted",
          "platform_message_id": "987654",
          "meaning": "QQ 平台已接受发送",
          "error_message": null,
          "updated_at": "2026-11-19T13:10:01Z"
        }
      ],
      "created_at": "2026-11-19T13:10:00Z"
    }
  ],
  "next_cursor": "older-msg-uuid-or-null",
  "has_more": true
}
```
> **重要**：消息的 `trace_id`（非空时）允许 `owner` 点击直接跳到透明观测台查看这一句回复背后完整的模型输入、记忆与工具调用。

### `POST /api/conversations/{conversation_id}/messages`（已登录且 `can_send=true`）
支持 `multipart/form-data`（推荐，零 base64 膨胀）或 `application/json`。
- `multipart/form-data` 字段：
  - `client_msg_id`（必填 UUID 字符串，幂等去重；发送失败重试时前端复用同一个 `client_msg_id`）
  - `text`（可选，最长 20,000 字符；若无附件则必填）
  - `reply_to_message_id`（可选）
  - `files`（0–8 个文件，总大小 ≤ 20 MiB；PNG/JPEG/WebP/GIF 自动识别为 `image`，其余为 `file`）
- `application/json` 兼容格式（纯文本或已上传附件 ID）：
  ```json
  {
    "client_msg_id": "client-uuid",
    "text": "帮我看一下这个日志",
    "reply_to_message_id": null
  }
  ```

响应 `202 Accepted`（重复 `client_msg_id` 且内容一致返回原消息 `200 OK`；内容冲突返回 `409`）：
```json
{
  "message": { "...同 Message 对象..." },
  "deduplicated": false
}
```

### `GET /api/attachments/{attachment_id}`（已登录且对所属会话有权限）
返回附件二进制流（带准确 `Content-Type`；图片 inline，普通文件 `Content-Disposition: attachment`）；若原件已被清理返回 `410 Gone`。

---

## 4. 实时事件流（WebSocket `/api/ws`）

连接建立时自动校验登录 Cookie。断线后前端按指数退避重连，重连后可补拉状态。

服务端推送统一信封：
```json
{
  "event": "message.created",
  "timestamp": "2026-11-19T13:10:02Z",
  "data": {}
}
```

### 事件类型一览

| `event` | 推送对象 | `data` 核心字段 |
| --- | --- | --- |
| `hello` | 当前连接 | `{ "server_version": "1.0.0", "role": "owner", "unread_approvals": 0 }` |
| `message.created` | 有权看该会话的连接 | `{ "conversation_id": "...", "message": { ... } }` |
| `message.updated` | 有权看该会话的连接 | `{ "conversation_id": "...", "message_id": "...", "status": "sent", "deliveries": [...] }` |
| `mio.status` | 有权看该会话的连接 | `{ "conversation_id": "...", "state": "thinking\|tool_running\|waiting_approval\|idle\|offline", "detail": "正在翻阅历史档案...", "trace_id": "..." }` |
| `mio.unsent` | `owner` / `root` | `{ "conversation_id": "...", "trace_id": "...", "trigger_kind": "chat", "stop_reason": "end_turn", "text": "...", "preview": "...", "length": 120 }` |
| `delivery.updated` | `owner` / `root` / 相关会话 | `{ "delivery_id": "...", "message_id": "...", "channel_type": "qq", "status": "accepted\|failed\|queued", "meaning": "...", "error_message": null }` |
| `approval.requested` | `owner` / `root` | 完整 `Approval` 对象（前端立刻弹窗提醒） |
| `approval.resolved` | `owner` / `root` | `{ "approval_id": "...", "status": "approved\|denied\|auto_approved\|expired", "resolved_at": "..." }` |
| `auto_approval.updated` | `owner` / `root` | `{ "active_window": { ... } \| null }` |
| `channel.status` | `owner` / `root` / `trusted` | `{ "channel_id": "qq-main", "channel_type": "qq", "enabled": true, "state": "connected\|reconnecting\|offline\|disabled", "detail": "..." }` |
| `initiative.event` | `owner` / `root` | 完整 `InitiativeEvent` 对象 |
| `system.status` | `owner` / `root` / `trusted` | `{ "host_uptime_sec": 3600, "kernel_ready": true, "pending_deliveries": 0 }` |

客户端可发轻量心跳：`{ "type": "ping" }` → 服务端回 `{ "event": "pong", "timestamp": "..." }`。

---

## 5. 透明观测台（Traces / Tools / Memory / Persona / Initiative）

> 权限：`owner` 与 `root` 可读写（`root` 仅在明确授权或运维排障查看，默认 `owner` 全权拥有记忆与人格视图）；`trusted` / `guest` 返回 `403`。

### 5.1 每轮模型输入与工具透视

- `GET /api/traces?conversation_id=&limit=30&before=` → 返回简略回合列表（`trace_id`, `conversation_id`, `trigger_kind`, `started_at`, `completed_at`, `engine_name`, `stop_reason`, `tool_call_count`, `injected_memory_count`, `error_message`）。
- `GET /api/traces/{trace_id}` → 返回完整透明详情：
  ```json
  {
    "trace_id": "trace-uuid",
    "conversation_id": "conv:owner",
    "isolation_scope_id": "scope:owner",
    "trigger_kind": "user_message",
    "started_at": "2026-11-19T13:10:00Z",
    "completed_at": "2026-11-19T13:10:04Z",
    "engine_name": "dsh-acp",
    "session_id": "dsh-sess-01",
    "model_input": {
      "persona_version": 3,
      "context_header": "...",
      "recent_window": [],
      "prompt_parts": []
    },
    "injected_memories": [
      {
        "layer": "L2",
        "id": "ep-uuid",
        "title": "桥边橘子汽水",
        "clarity": 0.48,
        "rendered_tier": "hazy",
        "rendered_text": "之前他有一次走错路，结果歪打正着碰上件挺开心的事。"
      }
    ],
    "mounted_tools": ["send_message", "history_search", "memory_recall", "..."],
    "tool_calls": [
      {
        "tool_name": "send_message",
        "arguments": { "text": "今天还有人在那儿拉琴吗？" },
        "result": { "delivery_id": "del-uuid", "status": "accepted" },
        "duration_ms": 42
      }
    ],
    "output_messages": ["今天还有人在那儿拉琴吗？"],
    "stop_reason": "end_turn",
    "error_message": null
  }
  ```

### 5.2 当前真实工具目录

- `GET /api/tools`（`owner` / `root`）
  ```json
  {
    "items": [
      {
        "name": "send_message",
        "provider": "mio-core",
        "category": "host_native",
        "enabled": true,
        "description": "向当前场合或指定人物/会话发送独立消息",
        "input_schema": { "type": "object", "properties": {} },
        "constraints": []
      }
    ]
  }
  ```

### 5.3 记忆库管理（L2 情景经历 + L3 精确事实）

- `GET /api/memory/episodes?scope=scope:owner&include_disabled=false&q=&limit=50`
  每项包含：`episode_id`, `audience_scope`, `title`, `vivid_text`, `hazy_text`, `faint_text`, `importance`, `current_clarity`, `current_tier` (`vivid|hazy|faint|faded`), `half_life_days`, `reinforce_count`, `pinned`, `disabled`, `source_message_ids`, `occurred_at`, `last_reinforced_at`。
- `PATCH /api/memory/episodes/{episode_id}`
  可局部更新：`{ "pinned": true, "disabled": false, "vivid_text": "...", "hazy_text": "...", "faint_text": "...", "importance": 0.8 }`。
- `POST /api/memory/consolidate-now`（手动触发一次整理测试，受每日上限或 `force: true` 控制）→ `{ "triggered": true, "processed_messages": 6 }`。
- `GET /api/memory/facts?scope=scope:owner&include_inactive=false`
  每项包含：`fact_id`, `audience_scope`, `category`, `subject`, `body`, `state` (`active|superseded|disabled`), `version`, `supersedes_fact_id`, `source_message_ids`, `valid_from`, `valid_until`, `updated_at`。
- `PATCH /api/memory/facts/{fact_id}` → 可编辑正文或切换 `state` (`active|disabled`)。

### 5.4 人格版本演化（Diff & 回滚）

- `GET /api/persona` → `{ "current_version": 3, "body": "...", "editor_kind": "mio", "reason": "...", "updated_at": "...", "has_reference_image": true, "reference_image_url": "/api/persona/reference-image" }`
- `GET /api/persona/versions` → 返回全部历史版本列表（按 `version` 降序，含完整 `body`, `editor_kind`, `reason`, `parent_version`, `created_at`，方便前端直接渲染任意两版 Diff）。
- `PUT /api/persona`（`owner`）→ `{ "body": "...", "reason": "手动修订" }` → 创建新版本。
- `POST /api/persona/rollback`（`owner`）→ `{ "target_version": 2, "reason": "回退到第 2 版" }` → 以第 2 版正文生成最新版本号（不抹除历史）。
- `GET /api/persona/reference-image` → 返回角色设定图鉴原图。

### 5.5 自主活动与 POI 兴趣点

- `GET /api/initiative/poi?include_archived=false` → 返回全部 `poi_items`。
- `POST /api/initiative/poi` / `PATCH /api/initiative/poi/{poi_id}` / `DELETE /api/initiative/poi/{poi_id}` → 增删改查兴趣点。
- `GET /api/initiative/events?limit=50` → 返回自主唤醒时间线（`event_id`, `trigger_kind`, `triggered_at`, `decision_summary`, `action_taken`, `skip_reason`, `target_person_id`, `delivery_ids`, `trace_id`）。
- `POST /api/initiative/trigger-now`（`owner`，用于主动联系验收/体验）→ 立即给澪一次自主思考机会，返回 `{ "event_id": "...", "trace_id": "..." }`。
- `GET /api/reminders?status=pending` / `DELETE /api/reminders/{reminder_id}` → 查看或取消待触发提醒/个人再唤醒。

---

## 6. 权限审批与限时自动批准（仅 `owner` / `root`）

> **安全铁律**：后端绝不接受来自 QQ 等外部通道的审批请求；以下接口仅允许 WebUI 管理员会话调用。

- `GET /api/approvals?status=pending&limit=50`
  ```json
  {
    "items": [
      {
        "approval_id": "apr-uuid",
        "trace_id": "trace-uuid",
        "tool_name": "shell_exec",
        "arguments": { "command": "Get-Process" },
        "reason": "检查本机占用端口的进程",
        "scope_summary": "领地外本机命令执行",
        "status": "pending",
        "created_at": "2026-11-19T13:12:00Z",
        "expires_at": "2026-11-19T13:17:00Z",
        "resolved_at": null,
        "auto_window_id": null
      }
    ],
    "active_auto_window": {
      "window_id": "win-uuid",
      "scope": "territory_external_readonly",
      "reason": "今晚排查任务授权",
      "starts_at": "2026-11-19T13:00:00Z",
      "expires_at": "2026-11-19T15:00:00Z"
    }
  }
  ```
- `POST /api/approvals/{approval_id}/resolve`
  请求：`{ "decision": "approve" | "deny" }`
  响应 `200`：更新后的 `Approval` 对象。
- `GET /api/approvals/auto-window` → 返回当前生效的限时自动批准窗口（或 `null`）及历史窗口列表。
- `POST /api/approvals/auto-window`（开启限时自动批准）
  请求：
  ```json
  {
    "duration_minutes": 60,
    "scope": "territory_external_readonly",
    "reason": "离开电脑 1 小时，允许自动只读排查"
  }
  ```
  > `scope` 枚举：`all_tools`（领地外高权工具操作，前端统一采用此范围并二次确认）| `territory_external_readonly`（历史兼容保留，领地外只读现已直接免审批放开）；`duration_minutes` 范围 `1`–`720`。
  响应 `201 Created`：新窗口对象（同时通过 WS 广播 `auto_approval.updated`）。
- `DELETE /api/approvals/auto-window`（一键急停撤销当前自动批准窗口）→ `204 No Content`。

---

## 7. 运行状态、热配置、插件与运维（Control）

- `GET /api/status`（`root` / `owner` / `trusted`）
  ```json
  {
    "host": {
      "version": "1.0.0",
      "platform": "windows",
      "pid": 12345,
      "uptime_sec": 7200,
      "memory_mib": 96,
      "dotnet_version": "10.0.4",
      "remote_proxy_mode": false
    },
    "engine": {
      "name": "dsh-acp",
      "ready": true,
      "active_scopes": 2,
      "stage": "idle",
      "since": "2026-11-19T13:10:05Z"
    },
    "channels": [
      {
        "channel_id": "qq-main",
        "channel_type": "qq",
        "display_name": "QQ (NapCat)",
        "enabled": true,
        "state": "connected",
        "detail": "身份已核验，连接正常",
        "connected_at": "2026-11-19T11:00:00Z",
        "last_error": null
      }
    ],
    "queues": {
      "queued_messages": 0,
      "pending_deliveries": 0,
      "pending_approvals": 0,
      "pending_reminders": 1
    },
    "usage_today": {
      "day_key": "2026-11-19",
      "chat_calls": 14,
      "memory_consolidation_calls": 2,
      "memory_consolidation_cap": 20,
      "initiative_calls": 3,
      "reminder_calls": 0,
      "guest_shared_used": 0,
      "guest_shared_cap": 50
    },
    "storage": {
      "db_bytes": 2457600,
      "attachments_bytes": 18432000,
      "attachments_warn_bytes": 2147483648
    }
  }
  ```
- `GET /api/deliveries?status=&limit=50`（`root` / `owner`）→ 查看投递账本与失败/待发队列。
- `POST /api/deliveries/{delivery_id}/retry`（`root` / `owner`）→ 手动重试指定失败/待发投递。
- `GET /api/config` / `PATCH /api/config`（`root` / `owner`）→ 读取与**热更新**运行配置（无需重启宿主）：
  ```json
  {
    "initiative": {
      "enabled": true,
      "active_start": "09:00",
      "active_end": "23:30",
      "min_interval_minutes": 45,
      "max_interval_minutes": 120,
      "min_idle_minutes": 10,
      "unreplied_soft_limit": 2,
      "unreplied_cooldown_minutes": 240,
      "quiet_until": null
    },
    "memory": {
      "consolidation_enabled": true,
      "idle_seconds": 300,
      "batch_size": 12,
      "daily_consolidation_cap": 20,
      "vivid_threshold": 0.65,
      "hazy_threshold": 0.30,
      "faint_threshold": 0.10
    },
    "chat": {
      "debounce_ms": 1200,
      "max_debounce_ms": 4000,
      "recent_window_size": 16
    },
    "quotas": {
      "guest_per_person_daily": 20,
      "guest_shared_pool_daily": 50
    },
    "storage": {
      "attachments_warn_mib": 2048,
      "external_cache_days": 30
    },
    "plugins": {
      "web_search": true,
      "python_exec": true,
      "documents": true,
      "shell_exec": true
    }
  }
  ```
- `GET /api/channels` / `POST /api/channels/{channel_id}/toggle` (`{ "enabled": false }`) / `POST /api/channels/{channel_id}/reconnect`（`root` / `owner`）
- `POST /api/control/restart-kernel`（`root` / `owner`）→ 重建模型内核进程；若正在生成返回 `409`。
- `POST /api/control/restart-host`（`root` / `owner`）→ 触发宿主优雅重启（退出码 `75` 供托盘或 systemd 重拉），返回 `202`。
- `GET /api/logs?source=host&lines=200`（`root` / `owner`）→ 返回最近日志行 `{ "source": "host", "lines": [...] }`。

---

## 8. 账号、人物与入口绑定管理（仅 `root`）

- `GET /api/admin/overview` → 一次性返回 `{ "accounts": [...], "persons": [...], "bindings": [...], "groups": [...] }`。
- `POST /api/admin/accounts` → 创建账号（同时可自动创建关联 `person` 或指定已有 `person_id`）：
  ```json
  {
    "username": "alice",
    "password": "at-least-10-chars",
    "role": "trusted",
    "display_name": "Alice",
    "preferred_name": "阿梨"
  }
  ```
- `PATCH /api/admin/accounts/{account_id}` → 修改密码、角色、禁用状态（自动递增 `session_epoch` 踢出旧会话）。
- `PATCH /api/admin/persons/{person_id}` → 修改称呼、备注、首选通道、主动同步通道列表（`sync_proactive_channels`）、个人额度覆盖（`daily_quota_override`, `use_shared_pool`）。
- `POST /api/admin/bindings` → 给某人物新增外部通道绑定：
  ```json
  {
    "person_id": "person-uuid",
    "channel_type": "qq",
    "channel_instance_id": "qq-main",
    "external_user_id": "123456789"
  }
  ```
- `DELETE /api/admin/bindings/{binding_id}` → 软撤销绑定（保留历史消息归属，不篡改旧记录）。
- `POST /api/admin/groups` / `PATCH /api/admin/groups/{conversation_id}` → 登记或修改群聊接入、管理人与额度策略。
