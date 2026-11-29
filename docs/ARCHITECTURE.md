# ProjectMio 后端架构与工程规范（V1 冻结基线）

> 本文档是 `E:\code\ProjrectMio` 的唯一架构真相源（Single Source of Truth），由架构协调者维护，供后端实现（GPT-6.2-Astra）严格照单落地，并与 `docs/API_CONTRACT.md` 保持 100% 一致。
>
> **铁律**：禁止自行新增文档未声明的硬编码限制、静默拦截规则、隐藏默认路由或未约定配置项。任何实现细节必须对用户和澪完全透明。

---

## 1. 核心设计原则

1. **御坂澪的定位**
   - 她是一只被爱着的“鱼”，来自 DeepSeek、生活在数字世界里的自主型 AI，由用户和 GPT 共同创造了起点。
   - **禁止助手化硬编码**：系统提示绝不再写入“你是 Fish 生活助理”，绝不再在普通聊天中常驻注入 `checkpoint / note / finish` 工单流程。
   - 关系保持开放不预设；探索欲、自尊心、创造欲作为内在动力；日常自然鲜活，认真做事时可靠利落。
2. **真插件化与去腾讯依赖**
   - `Mio.Core` 与 `Mio.Host` **零引用**任何 QQ / NapCat / OneBot 代码、工具名或配置字段。
   - 通用发送、联系人查询、提醒、记忆、历史翻查、运行状态全部属于宿主核心能力。
   - `Mio.Channels.QQ` 是完全独立、可随时停用或卸载的 `IChannelPlugin`。V2 将按同一接口优先接入 `Mio.Channels.Telegram`。
3. **本地 / 远端服务器跨平台兼容（Day 0 要求）**
   - `Mio.Core` 与 `Mio.Host` 必须同时原生运行于 **Windows** 与 **Linux 无桌面服务器**。
   - 核心与宿主中**禁止**使用 Windows 专属命名管道、注册表或 Win32 P/Invoke。
   - 路径统一使用 `Path.Combine` / 平台无关 API；配置允许环境变量覆盖；支持 `SIGTERM` / `SIGINT` 优雅停机；原生支持反向代理（Cloudflare Tunnel / Nginx）的 `ForwardedHeaders`（`X-Forwarded-Proto`、`X-Forwarded-For`、`X-Forwarded-Host`）及可配置 `PublicOrigins`。
   - `Mio.Tray` 为可选 Windows 桌面壳，仅通过**本机回环 HTTP API**与 `Mio.Host` 通信（申请一次性本地登录票据、查状态、触发优雅退出/重启），不反向侵入宿主核心。
4. **安全与审批红线**
   - **严禁通过 QQ（或任何第三方外部通道）批准权限请求**。
   - 所有高敏/领地外权限审批**仅允许在管理员权限（`owner` 或 `root`）的 WebUI 面板中完成**。
   - 支持管理员在 WebUI 开启**限时自动批准窗口**（指定时长与范围，可随时一键撤销，所有自动批准记录完整审计日志）。
5. **只读保护红线**
   - 对旧项目 `E:\code\FishAgent` 全程**绝对只读**，绝不修改、不重启、不写入其任何文件。

---

## 2. 代码规范（强制）

仓库根目录已复制 `E:\code\.editorconfig`，后端所有 C# 代码必须 100% 遵守 `E:\code\代码规范.md` 与 `.editorconfig`（冲突以 `.editorconfig` 为准）：

- **编码与格式**：UTF-8 with BOM、CRLF 换行、Tab 缩进、文件末尾留空行、K&R 大括号不换行（`if (x > 0) {`）、`switch` 的 `case` 与 `switch` 平齐。
- **命名铁律（禁止 `camelCase`，禁止 `_` / `m_` 前缀）**：
  - 类 / 结构体 / 枚举 / 接口 / 方法 / 属性 / 事件 / **所有字段（含 `private` / `static readonly`）**：`PascalCase`
  - `const` 常量：`SCREAMING_SNAKE_CASE`
  - 方法参数与局部变量：`snake_case`
- **语言特性**：文件范围命名空间（`namespace Mio.Core;`）、`using` 在文件最顶部、方法**禁止**使用 expression-bodied `=>`（必须使用 `{ ... }` 代码块）、逻辑等价时优先使用后缀自增 `x++`。

---

## 3. 解决方案与目录结构

```text
E:\code\ProjrectMio\
├─ .editorconfig
├─ .gitignore
├─ ProjectMio.slnx
├─ mio.example.json                 # 跨平台配置模板（不含敏感凭据）
├─ docs\
│  ├─ ARCHITECTURE.md               # 本文件
│  ├─ API_CONTRACT.md               # 前后端 REST + WebSocket 契约
│  └─ OPUS_FRONTEND_HANDOFF.md      # 给 Opus 的前端交接指南
├─ src\
│  ├─ Mio.Core\                     # 零 ASP.NET 依赖的核心领域库（net10.0）
│  │  ├─ Domain\                    # 人物、账号、会话、消息、投递、审批、记忆模型
│  │  ├─ Storage\                   # SQLite 初始化、迁移与仓储（单库 mio.sqlite + FTS5）
│  │  ├─ Plugins\                   # IChannelPlugin、IToolPlugin、PluginHost 注册中心
│  │  ├─ Engine\                    # IAgentEngine 抽象、DshAcpEngine、DeepSeekApiEngine(预留)
│  │  ├─ Context\                   # 按隔离域组装上下文、L1b 短期窗口、透明 Trace 记录
│  │  ├─ Memory\                    # 四层记忆引擎、半衰期衰减、异步整理队列、L0 翻档、人格版本
│  │  ├─ Initiative\                # POI 兴趣管理、活跃节律调度、双轨主动联系路由
│  │  ├─ Chat\                      # 自然聊天流（防抖合并、分条回复、插话打断与已送达回执）
│  │  ├─ Tools\                     # 宿主原生工具（send/contacts/history/memory/persona/poi/wake/status）
│  │  └─ Security\                  # 角色权限、额度统计、审批队列与限时自动批准窗口
│  ├─ Mio.Host\                     # ASP.NET Core 宿主（net10.0，Windows/Linux 通用）
│  │  ├─ Api\                       # REST 端点（严格对齐 API_CONTRACT.md）
│  │  ├─ Realtime\                  # WebSocket 事件广播中心（/api/ws）
│  │  ├─ Auth\                      # Session Cookie、CSRF/Origin、反代 ForwardedHeaders、本地票据
│  │  ├─ Hosting\                   # 后台服务、优雅停机、静态托管 web/dist
│  │  └─ Program.cs
│  ├─ Mio.Channels.QQ\              # 独立 QQ / NapCat OneBot11 插件（net10.0，可移除）
│  └─ Mio.Tray\                     # 可选 Windows 托盘程序（net10.0-windows，仅调本机 HTTP API）
├─ tests\
│  └─ Mio.Tests\                    # xUnit 自动化测试（含 FakeClock 遗忘实验、无 QQ 解耦验收）
└─ web\                             # Opus 独立开发的前端目录
   ├─ assets\                       # mio-avatar.jpg、mio-full.jpg
   └─ mock-server.cjs               # 零依赖离线 REST + WebSocket Mock Server
```

---

## 4. 人物、账号、角色与会话隔离模型

### 4.1 账号与角色（4 种角色）

| 角色 (`role`) | 是否绑定 `person_id` | 权限边界 | 模型额度 |
| --- | --- | --- | --- |
| `root` | **否**（`null`，独立系统账号） | 管理账号、人物、通道绑定、群配置、安全审批、系统设置；不参与以“朋友/伴侣”身份与澪日常对话 | 不适用 |
| `owner` | **是**（代表你本人） | 主线统一对话、透明观测台、记忆/人格管理、自主活动配置、权限审批与限时自动批准、重启内核/宿主 | **永不限额** |
| `trusted` | **是** | 独立私聊对话、查看基础运行状态（不含他人隐私） | 默认不限额，可由 `owner`/`root` 设个人日上限 |
| `guest` | **是** | 仅自身对话 | 个人日上限（默认 20）+ 共享日总池（默认 50），均可在 WebUI 热改 |

### 4.2 多入口绑定与历史归属保护

- 每个人由不可变 UUID `person_id` 标识；账号名、显示名、QQ 号均可变化。
- `channel_bindings` 支持**一人绑定多入口**（如 Web + 多个 QQ + 未来 Telegram）。
- 解除绑定或转移号码时，旧记录设 `active = 0, revoked_at = now`，**历史消息的 `sender_person_id` 永不篡改**，避免旧消息串人。
- 未绑定的外部发言人保留 `sender_external_id`（如 `qq:999999`），绝不按昵称自动合并。

### 4.3 隔离域（`isolation_scope_id`）与统一主线流

- **物理上下文隔离**：每个隔离域拥有独立的 `IAgentEngine` 会话（即独立的 DSH Session），互不共享模型上下文：
  1. `scope:owner` —— **你本人的统一主线私域**：你的 WebUI 主线对话 + 你的 QQ 私聊 + 未来 Telegram 私聊 + 澪对你的主动联系/提醒，全部落入同一个 `conversation_id = conv:owner`（`kind = owner_unified`），每条消息标注真实 `source_channel`（`web | qq | telegram | mio_initiative | reminder`）。
  2. `scope:person:<person_id>` —— 其他人的私聊（不同人严格隔离）。
  3. `scope:group:<channel_type>:<external_group_id>` —— 每个群聊各自隔离；群内每条消息保留各自真实发言人 `sender_person_id` / `sender_external_id`。
- **隐私硬边界**：`scope:owner` 的私聊记忆（`audience_scope = scope:owner`）**绝不注入**到任何群聊或他人私聊上下文中。

---

## 5. SQLite 数据模型（单库 `runtime/mio.sqlite`，WAL 模式）

全部使用参数化 SQL（`Microsoft.Data.Sqlite`），彻底淘汰旧版拼接 SQL 字面量与 JSON 磁盘双写。

### 核心表清单

1. **`persons`**
   - `person_id TEXT PRIMARY KEY` (UUID)
   - `display_name TEXT NOT NULL`
   - `preferred_name TEXT` (澪对对方的称呼，可留空自然形成)
   - `notes TEXT NOT NULL DEFAULT ''`
   - `preferred_channel TEXT NOT NULL DEFAULT 'web'`
   - `sync_proactive_channels_json TEXT NOT NULL DEFAULT '[]'` (主动联系/提醒时同步投递的外部通道类型列表)
   - `daily_quota_override INTEGER` (`NULL`=按角色默认, `-1`=不限, `>=0`=具体次数)
   - `use_shared_pool INTEGER` (`NULL`=按角色默认, `0`/`1`)
   - `created_at TEXT NOT NULL`, `updated_at TEXT NOT NULL`
2. **`accounts`**
   - `account_id TEXT PRIMARY KEY` (UUID)
   - `username TEXT NOT NULL UNIQUE`
   - `password_hash BLOB NOT NULL`, `password_salt BLOB NOT NULL` (PBKDF2-SHA256, 210,000 次)
   - `role TEXT NOT NULL CHECK(role IN ('root','owner','trusted','guest'))`
   - `person_id TEXT REFERENCES persons(person_id)` (`root` 必须为 `NULL`)
   - `session_epoch INTEGER NOT NULL DEFAULT 1` (修改密码/角色递增，立即踢出旧会话)
   - `disabled INTEGER NOT NULL DEFAULT 0`
   - `created_at TEXT NOT NULL`, `updated_at TEXT NOT NULL`
3. **`channel_bindings`**
   - `binding_id TEXT PRIMARY KEY` (UUID)
   - `person_id TEXT NOT NULL REFERENCES persons(person_id)`
   - `channel_type TEXT NOT NULL` (`qq`, `telegram`, ...)
   - `channel_instance_id TEXT NOT NULL DEFAULT 'default'`
   - `external_user_id TEXT NOT NULL`
   - `verified INTEGER NOT NULL DEFAULT 1`
   - `active INTEGER NOT NULL DEFAULT 1`
   - `created_at TEXT NOT NULL`, `revoked_at TEXT`
   - 唯一部分索引：`UNIQUE(channel_type, channel_instance_id, external_user_id) WHERE active = 1`
4. **`conversations`**
   - `conversation_id TEXT PRIMARY KEY`
   - `kind TEXT NOT NULL CHECK(kind IN ('owner_unified','private','group'))`
   - `isolation_scope_id TEXT NOT NULL`
   - `title TEXT NOT NULL`
   - `channel_type TEXT` (群或单通道私聊对应通道)
   - `external_conversation_id TEXT`
   - `owner_person_id TEXT REFERENCES persons(person_id)`
   - `group_manager_person_id TEXT REFERENCES persons(person_id)`
   - `quota_policy_json TEXT`
   - `last_message_at TEXT`, `created_at TEXT NOT NULL`, `updated_at TEXT NOT NULL`
5. **`messages` + `messages_fts`（L0 永久原始档案）**
   - `message_id TEXT PRIMARY KEY` (UUID)
   - `conversation_id TEXT NOT NULL REFERENCES conversations(conversation_id)`
   - `isolation_scope_id TEXT NOT NULL`
   - `client_msg_id TEXT` (Web 端提交幂等键；部分唯一索引 `UNIQUE(conversation_id, client_msg_id) WHERE client_msg_id IS NOT NULL`)
   - `platform_event_id TEXT` (外部平台事件去重键；部分唯一索引 `UNIQUE(source_channel, platform_event_id) WHERE platform_event_id IS NOT NULL`)
   - `sender_kind TEXT NOT NULL CHECK(sender_kind IN ('person','mio','system'))`
   - `sender_person_id TEXT REFERENCES persons(person_id)`
   - `sender_external_id TEXT`
   - `sender_display_name TEXT NOT NULL`
   - `source_channel TEXT NOT NULL` (`web`, `qq`, `telegram`, `mio_initiative`, `reminder`, `system`)
   - `content_text TEXT NOT NULL DEFAULT ''`
   - `attachments_json TEXT NOT NULL DEFAULT '[]'`
   - `reply_to_message_id TEXT`
   - `trace_id TEXT` (若是澪发出，关联到本次 `turn_traces`)
   - `consolidated INTEGER NOT NULL DEFAULT 0` (是否已被后台 L2 整理器处理)
   - `status TEXT NOT NULL DEFAULT 'sent'` (`queued`, `processing`, `sent`, `failed`, `partial`)
   - `created_at TEXT NOT NULL`
   - `messages_fts`: FTS5 虚拟表（按 `content_text`, `sender_display_name` 建索引，供 `history_search` 毫秒级全文检索）。
6. **`deliveries`（统一投递账本，不再按相同文本建唯一索引！）**
   - `delivery_id TEXT PRIMARY KEY` (UUID)
   - `message_id TEXT NOT NULL REFERENCES messages(message_id)`
   - `conversation_id TEXT NOT NULL`
   - `recipient_person_id TEXT`
   - `channel_type TEXT NOT NULL`, `channel_instance_id TEXT NOT NULL DEFAULT 'default'`
   - `target_address TEXT NOT NULL`
   - `status TEXT NOT NULL CHECK(status IN ('queued','accepted','delivered','failed','uncertain'))`
   - `platform_message_id TEXT`, `meaning TEXT`, `error_message TEXT`
   - `attempt_count INTEGER NOT NULL DEFAULT 0`, `next_retry_at TEXT`
   - `created_at TEXT NOT NULL`, `updated_at TEXT NOT NULL`
7. **`attachments`（分治文件元数据）**
   - `attachment_id TEXT PRIMARY KEY` (UUID)
   - `message_id TEXT REFERENCES messages(message_id)`
   - `conversation_id TEXT NOT NULL`
   - `kind TEXT NOT NULL CHECK(kind IN ('image','file','audio'))`
   - `original_name TEXT NOT NULL`, `mime_type TEXT NOT NULL`, `size_bytes INTEGER NOT NULL`, `sha256 TEXT NOT NULL`
   - `storage_path TEXT` (相对 `runtime/attachments/`；原件清理后置空但元数据永留)
   - `summary_text TEXT NOT NULL DEFAULT ''`
   - `retention_policy TEXT NOT NULL DEFAULT 'keep'` (`keep`, `cache_30d`, `ring_24h`)
   - `deleted_blob_at TEXT`, `created_at TEXT NOT NULL`
8. **`persona_versions`（人格完整演化史）**
   - `version INTEGER PRIMARY KEY AUTOINCREMENT`
   - `body TEXT NOT NULL` (无硬性 16KB 截断，允许大幅修改)
   - `editor_kind TEXT NOT NULL CHECK(editor_kind IN ('root','owner','mio','migration'))`
   - `editor_account_id TEXT REFERENCES accounts(account_id)`, `editor_username TEXT`
   - `reason TEXT NOT NULL`
   - `parent_version INTEGER`
   - `created_at TEXT NOT NULL`
9. **`memory_episodes`（L2 三层清晰度情景经历）**
   - `episode_id TEXT PRIMARY KEY` (UUID)
   - `audience_scope TEXT NOT NULL` (如 `scope:owner` 或 `scope:group:...`)
   - `participant_person_ids_json TEXT NOT NULL DEFAULT '[]'`
   - `title TEXT NOT NULL`
   - `vivid_text TEXT NOT NULL`
   - `hazy_text TEXT NOT NULL`
   - `faint_text TEXT NOT NULL`
   - `importance REAL NOT NULL` (`0.1`–`1.0`)
   - `base_clarity REAL NOT NULL DEFAULT 1.0` (`0.0`–`1.0`)
   - `half_life_days REAL NOT NULL` (默认 `7.0 + importance * 35.0`)
   - `reinforce_count INTEGER NOT NULL DEFAULT 0`
   - `pinned INTEGER NOT NULL DEFAULT 0`
   - `disabled INTEGER NOT NULL DEFAULT 0`
   - `source_message_ids_json TEXT NOT NULL DEFAULT '[]'`
   - `keywords TEXT NOT NULL DEFAULT ''`
   - `occurred_at TEXT NOT NULL`, `last_reinforced_at TEXT NOT NULL`, `created_at TEXT NOT NULL`, `updated_at TEXT NOT NULL`
10. **`memory_facts`（L3 精确事实、偏好与约定）**
    - `fact_id TEXT PRIMARY KEY` (UUID)
    - `audience_scope TEXT NOT NULL`
    - `subject_person_id TEXT`
    - `category TEXT NOT NULL CHECK(category IN ('preference','commitment','fact','relationship','correction'))`
    - `subject TEXT NOT NULL`, `body TEXT NOT NULL`
    - `state TEXT NOT NULL CHECK(state IN ('active','superseded','disabled'))`
    - `version INTEGER NOT NULL DEFAULT 1`
    - `supersedes_fact_id TEXT`
    - `source_message_ids_json TEXT NOT NULL DEFAULT '[]'`
    - `valid_from TEXT NOT NULL`, `valid_until TEXT`
    - `created_at TEXT NOT NULL`, `updated_at TEXT NOT NULL`
11. **`thought_notes`（L1b 短便签）**
    - `note_id TEXT PRIMARY KEY`, `isolation_scope_id TEXT NOT NULL`, `body TEXT NOT NULL`, `updated_at TEXT NOT NULL`, `expires_at TEXT`
12. **`poi_items`（自由兴趣点清单，不限数量）**
    - `poi_id TEXT PRIMARY KEY`, `title TEXT NOT NULL`, `description TEXT NOT NULL DEFAULT ''`, `status TEXT NOT NULL CHECK(status IN ('active','paused','done','archived'))`, `priority INTEGER NOT NULL DEFAULT 50`, `notes TEXT NOT NULL DEFAULT ''`, `last_touched_at TEXT NOT NULL`, `created_at TEXT NOT NULL`, `updated_at TEXT NOT NULL`
13. **`reminders`（定时提醒与个人再唤醒）**
    - `reminder_id TEXT PRIMARY KEY`, `purpose TEXT NOT NULL CHECK(purpose IN ('reminder','personal_wake'))`, `creator_person_id TEXT`, `target_person_id TEXT`, `target_conversation_id TEXT`, `topic TEXT NOT NULL`, `due_at TEXT NOT NULL`, `status TEXT NOT NULL CHECK(status IN ('pending','fired','cancelled'))`, `created_at TEXT NOT NULL`, `fired_at TEXT`
14. **`initiative_events`（自主活动透明时间线）**
    - `event_id TEXT PRIMARY KEY`, `trigger_kind TEXT NOT NULL`, `triggered_at TEXT NOT NULL`, `decision_summary TEXT NOT NULL`, `action_taken TEXT NOT NULL`, `skip_reason TEXT`, `target_person_id TEXT`, `delivery_ids_json TEXT NOT NULL DEFAULT '[]'`, `trace_id TEXT`
15. **`turn_traces`（每轮真实输入与工具透视）**
    - `trace_id TEXT PRIMARY KEY`, `conversation_id TEXT`, `isolation_scope_id TEXT NOT NULL`, `trigger_kind TEXT NOT NULL`, `started_at TEXT NOT NULL`, `completed_at TEXT`, `engine_name TEXT NOT NULL`, `session_id TEXT`, `model_input_json TEXT NOT NULL`, `injected_memories_json TEXT NOT NULL`, `mounted_tools_json TEXT NOT NULL`, `tool_calls_json TEXT NOT NULL DEFAULT '[]'`, `output_messages_json TEXT NOT NULL DEFAULT '[]'`, `stop_reason TEXT`, `error_message TEXT`
16. **`approvals` & `auto_approval_windows`（WebUI 专属审批与限时自动批准）**
    - `approvals`: `approval_id`, `trace_id`, `tool_name`, `arguments_json`, `reason`, `scope_summary`, `status` (`pending|approved|denied|auto_approved|expired`), `resolved_by_account_id`, `auto_window_id`, `created_at`, `expires_at`, `resolved_at`
    - `auto_approval_windows`: `window_id`, `created_by_account_id`, `scope` (`territory_external_readonly|all_tools`), `reason`, `starts_at`, `expires_at`, `revoked_at`
17. **`usage_records`**
    - `record_id INTEGER PRIMARY KEY AUTOINCREMENT`, `day_key TEXT NOT NULL` (按配置时区如 `Asia/Shanghai` 的 `yyyy-MM-dd`), `category TEXT NOT NULL CHECK(category IN ('chat','memory_consolidation','initiative','reminder'))`, `person_id TEXT`, `conversation_id TEXT`, `role_at_call TEXT`, `counted_in_shared_pool INTEGER NOT NULL DEFAULT 0`, `created_at TEXT NOT NULL`
18. **`kv_config`**
    - `key TEXT PRIMARY KEY`, `value_json TEXT NOT NULL`, `updated_at TEXT NOT NULL`（全部运行参数支持 WebUI 热更新，无需重启宿主）

---

## 6. 五层记忆与衰减算法规范

### 6.1 层级与上下文组装

每轮触发模型前，`ContextBuilder` 按当前 `isolation_scope_id` 与时间 `Clock.GetUtcNow()` 组装结构化视图，并同步写入 `turn_traces`：
1. **生效人格原文**（`persona_versions` 最新版本）+ 极简宿主能力边界说明（无“生活助理/工单”措辞）。
2. **当前场合与发言人**：真实 `person_id`、称呼、角色、当前通道、听众列表、当前时间。
3. **L1b 短期工作窗口**：仅在新建/重建 `IAgentEngine` 会话时（或跨入口切换时）注入该隔离域最近 `N` 条（默认 16 条）真实对话原文 + 当前有效 `thought_notes` 短便签。平时活跃会话直接依托 `L1a` 超短期上下文复用缓存。
4. **L2 情景经历视图**：
   - 仅检索 `audience_scope == 当前隔离域` 且 `disabled == 0` 的经历；
   - 实时计算清晰度：
     - `effective_half_life = half_life_days * (1.0 + 0.5 * reinforce_count)`
     - `elapsed_days = max(0, (now - last_reinforced_at).TotalDays)`
     - `clarity = pinned ? 1.0 : clamp(base_clarity * Math.Pow(0.5, elapsed_days / effective_half_life), 0.0, 1.0)`
   - 分层渲染阈值（显式配置、可测试验证）：
     - `clarity >= 0.65` → 注入 `vivid_text`（清晰）
     - `0.30 <= clarity < 0.65` → 注入 `hazy_text`（模糊大意）
     - `0.10 <= clarity < 0.30` → 注入 `faint_text`（微弱印象）
     - `clarity < 0.10` → **彻底不注入**（日常遗忘）
   - 预算控制：按清晰度 × 与当前消息相关性排序，默认最多注入 8 条、总计 ≤ 2400 字符；每条标注清晰度层级与来源 ID。
5. **L3 精确事实与约定**：注入 `audience_scope == 当前隔离域` 且 `state == 'active'` 且在有效期内的条目（默认最多 20 条）；`superseded` 与 `disabled` 永不注入。
6. **遗忘保真机制**：当某条记忆被用户/澪明确 `disabled` 或测试触发会话刷新时，宿主主动轮换该隔离域的 `L1a` 会话（新建干净会话并由 `ContextBuilder` 按最新视图重建），确保旧上下文摘要绝不偷偷带回已遗忘/已停用的内容。

### 6.2 后台异步整理（Memory Consolidator）

- **触发条件**（`kv_config` 可热改）：同一隔离域有未整理消息（`consolidated = 0`）且满足以下任一条件：
  1. 距最后一条消息静默满 `memory.idle_seconds`（默认 300 秒 / 5 分钟）；
  2. 未整理消息条数达到 `memory.batch_size`（默认 12 条）。
- **开销保护阀**（全部 WebUI 可见可调）：
  - `memory.consolidation_enabled`（默认 `true`，一键开关）；
  - `memory.daily_consolidation_cap`（默认 `20` 次/日，超限暂缓，次日自动继续）；
  - 每次整理计入 `usage_records(category = 'memory_consolidation')`，与日常对话分开统计。
- **反编造提示与输出**：严格要求 JSON Schema 输出 `{ episodes[], reinforcements[], fact_updates[] }`，每条必须附带 `source_message_ids`，纯寒暄返回空数组。

---

## 7. 自然聊天流与自主活动（POI）

### 7.1 自然聊天流（ChatFlow）

- **消息防抖合并**：同一会话短时间内连续收到同一人的多条消息，合并等待 `debounce_ms`（默认 1200ms，最长 4000ms，WebUI 可调；绝不硬编码检测“等下/我找”关键词）后作为同一次上下文输入交给澪。
- **发言方式**：
  - 发言（单条或分条）一律由澪在回合中主动调用 `send_message` 完成；
  - 未调用 `send_message` 即表示本轮保持沉默（不再对纯文本输出做自动补发，也不再使用 `[[SILENT]]` 标签）；
  - **插话打断**：当用户在新一轮尚未结束时发出新消息，宿主中断当前生成、记录已实际送达的句子，把“已送达回执 + 用户新消息”一并交给下一轮。
- **统一主线流路由**：
  - `owner` 在 WebUI 发消息 → 回复落盘 `conv:owner` 并 WebSocket 实时推给 WebUI（不刷屏发 QQ）；
  - `owner` 在 QQ 发消息 → 回复既落盘 `conv:owner`（WebUI 同步看到），又经 QQ 插件发回 QQ；
  - 澪主动联系 `owner` / 定时提醒 → 落盘 `conv:owner` + WebSocket 推送通知，**同时**按 `owner.sync_proactive_channels` 遍历已启用且在线的外部通道（如 QQ、未来 Telegram）同步发出，每条通道记独立 `deliveries` 回执。

### 7.2 自主活动引擎（Initiative + POI）

- **全部参数热配置**（`kv_config`，彻底废除旧版硬编码）：
  - `initiative.enabled`（默认 `true`）
  - `initiative.active_start` / `active_end`（默认 `"09:00"` – `"23:30"`，支持分钟级 `HH:mm`）
  - **强制谷价时段约束（`OffPeakWakePolicy`）**：自动节律唤醒（`rhythm`）与上述活跃时段取交集，强制仅在 DeepSeek 峰谷分时定价（北京时间 UTC+8）的谷价安全窗口内执行；工作日（周一至周五）在谷变峰前预留 15 分钟缓冲，禁止于 `08:45–12:00` 与 `13:45–18:00` 自动唤醒，落入该区间的 `next_wake_at` 会自动顺延至下一个谷价起点（`12:00` / `18:00`），周末全天为谷价；手动触发（`manual_trigger`）与定时提醒/个人再唤醒（`reminders`）不受此限制。
  - `initiative.min_interval_minutes` / `max_interval_minutes`（默认 `45` – `120` 分钟随机）
  - `initiative.min_idle_minutes`（默认 `10` 分钟，仅统计与 `owner` 的最近对话）
  - `initiative.unreplied_soft_limit`（默认 `2`：连续主动发给 `owner` 达 2 条未获回复时，进入温和冷却 `unreplied_cooldown_minutes` 默认 `240` 分钟，绝不永久拉黑；`owner` 一回话立刻清零）
  - `initiative.quiet_until`（免打扰截止时间，可由用户或澪设置；常规自主活动遵守，重要提醒按配置决定）
- **醒来流程**：把当前时间、距上次和 `owner` 说话时长、当前 `poi_items`、近期 `L2` 经历与 `L3` 约定、当前在线通道列表交给澪 → 澪自由决定继续探索/写领地文件/查历史/定下次个人唤醒/主动找人说话/安静潜水 → 完整记录到 `initiative_events`。

---

## 8. 宿主原生工具目录（零 QQ 耦合）

以下工具由宿主内置 MCP Server（通过 `stdio` 或本机回环 HTTP，不依赖 Windows 命名管道）提供给 `IAgentEngine`：

| 工具名 | 参数 | 说明 |
| --- | --- | --- |
| `send_message` | `text`, `recipient?: { person_id? \| conversation_id? }`, `channel_override?` | 立即发送一条独立消息；省略 `recipient` 回复当前场合；返回标准回执（含每条通道 `delivery_id` 与真实状态） |
| `contacts_list` / `contacts_get` | `query?` / `person_id` | 查询已知人物、称呼、备注、私聊活跃状态、已绑定可用入口与当前通道在线状态 |
| `contacts_update` | `person_id`, `preferred_name?`, `notes?` | 更新人物称呼与跨会话关系备注（仅主人主线可用，更新后对应人物会话自动可见） |
| `history_search` | `query`, `conversation_id?`, `person_id?`, `limit?` | 自主检索 L0 原始对话档案（FTS5；主人主线支持跨会话检索，非主人场合仅限当前隔离域） |
| `history_read` | `conversation_id`, `before_message_id?`, `limit?` | 按时间顺序翻阅原始档案上下文（主人主线可翻阅其他会话，非主人场合仅限当前隔离域） |
| `memory_recall` | `query?`, `limit?`, `person_id?`, `scope?` | 主动按线索回想当前清晰度下可见的 L2/L3 与公共记忆（主人主线支持跨会话检索） |
| `fact_commit` | `action: upsert\|supersede\|disable`, `fact_id?`, `category`, `subject`, `body`, `valid_until?`, `scope?`, `person_id?` | 维护精确事实、偏好与约定（主人主线支持 `scope: global / person:<id>` 或 `person_id` 写入跨会话记忆） |
| `persona_update` | `mode: patch\|replace`, `find?`, `body`, `reason` | 允许澪局部微调或大幅重写自己的人格，自动存档新版本 |
| `thought_note` | `body` (空字符串清除) | 读写当前隔离域的短期便签 |
| `poi_manage` | `action: list\|upsert\|status\|delete`, `poi_id?`, `title?`, `description?`, `status?`, `notes?` | 管理澪自己的兴趣点与探索进度 |
| `schedule_wake` | `action: create\|cancel\|list`, `reminder_id?`, `at?`, `topic?`, `purpose: reminder\|personal_wake`, `target_person_id?` | 创建、查看、取消提醒或个人再唤醒 |
| `quiet_until` | `at` (`ISO 8601` 或 `clear`) | 设置或清除自主活动静音期 |
| `runtime_status` | 无 | 让澪自己查看宿主、通道插件、队列、额度、当前可用工具及审批状态 |
| `persona_reference_image` | 无 | 查看角色设定图鉴原图（若存在） |
| `attachment_read` | `attachment_id` | 读取当前隔离域内的聊天附件（图片原样返回 MCP image content，其他文件拷入领地 `inbox/attachments/` 并返回路径） |

### 可开关实用插件（独立注册）
- 文件工具（`TerritoryRoot`，默认 `D:\Fish` / Linux 可配任意目录）：领地内自由读写删；领地外允许只读（`territory_read` / `territory_list`，面对 `guest` 访客时提醒勿随意读取），写删严锁领地内
- 终端命令执行（Windows 用 `pwsh`，Linux 用 `bash`；领地内直行，领地外走 WebUI 审批）
- 网页抓取（`web_fetch` 流式限额读取与截断）、Python 执行

### 独立通道插件契约（`IChannelPlugin`）
- `ChannelId`、`ChannelType`（如 `qq`、`telegram`）、`DisplayName`
- `StartAsync(ChannelContext ctx, CancellationToken ct)` / `StopAsync()`
- `SendAsync(OutboundMessage msg, CancellationToken ct)` → 返回 `DeliveryReceipt(Status, PlatformMessageId, Meaning, Error)`
- `GetStatus()` → `{ state, detail, connected_at, last_error }`
- `ReconnectAsync()`
- 可选提供该通道专属扩展工具（如 QQ 插件可选注册 `qq_call` / `qq_save_media`），插件关闭时自动从模型工具列表中摘除。

---

## 9. 后端与内核通信、安全与反代兼容性

1. **鉴权与会话**：
   - 浏览器端采用 `HttpOnly` + `SameSite=Lax`（跨子域反代友好）Cookie，反代 HTTPS 时由 `ForwardedHeaders` 自动识别并置 `Secure=true`；
   - 非 `GET/HEAD/OPTIONS` 的 API 请求校验 `Origin` 属于本机或配置的 `PublicOrigins`；
   - `Mio.Tray` 一键打开 WebUI：仅本机 `127.0.0.1` 请求 `/api/auth/tray-ticket`（携带启动时写入状态目录仅当前用户可读的本地控制密钥 `tray.secret`），换取 2 分钟一次性登录链接；公网访问该端点一律返回 403。
2. **远程服务器兼容**：
   - `mio.local.json` 支持 `ListenUrl`（默认本机 `http://127.0.0.1:18765`，服务器可配 `http://0.0.0.0:18765` 配合 Nginx/Caddy/Cloudflare Tunnel）；
   - `WebDistPath` 指向前端编译输出目录（默认 `web/dist`），未构建时仍完整服务 `/api/*` 与 `/api/ws`；
   - 宿主日志统一写结构化文本到 `runtime/logs/host.log`（按天滚动）+ 标准输出，Linux systemd / Docker / Windows 托盘全部无障碍采集。

---

## 10. V1 分阶段实施与验收计划

- **阶段 1**：`ProjectMio.slnx` 骨架、`Mio.Core` 存储/模型/权限/插件总线、`Mio.Host` 完整 REST + WebSocket 骨架与基础测试（跑通给 Opus 真联调）。
- **阶段 2**：`IAgentEngine`（`DshAcpEngine` 按隔离域独立会话 + `DeepSeekApiEngine` 预留骨架）、自然聊天流、全部宿主原生工具、实用插件、WebUI 审批与限时自动批准窗口。
- **阶段 3**：五层记忆与衰减引擎、后台整理队列与开销护栏、L0 FTS 翻档、人格演化版本、POI 自主活动与双轨投递 + **FakeClock 遗忘/强化/纠错/隐私隔离自动化验收**。
- **阶段 4**：独立 `Mio.Channels.QQ` 插件（含“卸载 QQ 宿主全功能运行”验收）、`Mio.Tray` Windows 托盘、`FishAgent` 只读数据导入器与“接得上昨天”连续性对照验收。
