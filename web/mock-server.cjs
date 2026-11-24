'use strict';

const http = require('node:http');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

const args = process.argv.slice(2);
const roleArg = args.find(a => a.startsWith('--role='));
const portArg = args.find(a => a.startsWith('--port='));
const DEFAULT_ROLE = roleArg ? roleArg.split('=')[1] : 'owner';
const PORT = portArg ? Number(portArg.split('=')[1]) : 5099;
const WEB_DIR = __dirname;
const ASSETS_DIR = path.join(WEB_DIR, 'assets');
const DIST_DIR = path.join(WEB_DIR, 'dist');

const nowIso = () => new Date().toISOString();
const uuid = () => crypto.randomUUID();

// ---- In-memory Mock State ----
const persons = [
	{
		person_id: 'p-owner-0001',
		display_name: 'Wang',
		preferred_name: '你',
		notes: '共同创造御坂澪的人',
		preferred_channel: 'web',
		sync_proactive_channels: ['qq'],
		daily_quota_override: -1,
		use_shared_pool: false,
		created_at: '2026-11-10T11:53:00Z',
		updated_at: '2026-11-19T12:00:00Z'
	},
	{
		person_id: 'p-trusted-0002',
		display_name: 'Alice',
		preferred_name: '阿梨',
		notes: '测试信任好友',
		preferred_channel: 'qq',
		sync_proactive_channels: ['qq'],
		daily_quota_override: 80,
		use_shared_pool: false,
		created_at: '2026-11-14T08:00:00Z',
		updated_at: '2026-11-18T08:00:00Z'
	}
];

const accounts = [
	{ account_id: 'acc-root', username: 'root', role: 'root', person_id: null, disabled: false, created_at: '2026-11-10T11:50:00Z' },
	{ account_id: 'acc-owner', username: 'wang', role: 'owner', person_id: 'p-owner-0001', disabled: false, created_at: '2026-11-10T11:53:00Z' },
	{ account_id: 'acc-trusted', username: 'alice', role: 'trusted', person_id: 'p-trusted-0002', disabled: false, created_at: '2026-11-14T08:00:00Z' },
	{ account_id: 'acc-guest', username: 'guest', role: 'guest', person_id: 'p-trusted-0002', disabled: false, created_at: '2026-11-15T08:00:00Z' }
];

const bindings = [
	{
		binding_id: 'bind-0001',
		person_id: 'p-owner-0001',
		channel_type: 'qq',
		channel_instance_id: 'qq-main',
		external_user_id: '3068642071',
		verified: true,
		active: true,
		created_at: '2026-11-10T12:00:00Z',
		revoked_at: null
	}
];

const groups = [
	{
		conversation_id: 'conv:group:qq:1028702961',
		title: 'QQ 群 · 1028702961',
		channel_type: 'qq',
		external_conversation_id: 'group:1028702961',
		group_manager_person_id: 'p-owner-0001',
		quota_policy: { daily_limit: 50, shared: true }
	}
];

const conversations = [
	{
		conversation_id: 'conv:owner',
		kind: 'owner_unified',
		isolation_scope_id: 'scope:owner',
		title: '御坂澪',
		channel_type: 'unified',
		can_send: true,
		mio_state: 'idle',
		last_message_preview: '哼，我只是顺手帮你把那段代码看完了而已……才不是特意留意的！',
		last_message_at: '2026-11-19T12:35:00Z',
		pending_delivery_count: 0
	},
	{
		conversation_id: 'conv:group:qq:1028702961',
		kind: 'group',
		isolation_scope_id: 'scope:group:qq:1028702961',
		title: 'QQ 群 · 1028702961',
		channel_type: 'qq',
		can_send: false,
		mio_state: 'idle',
		last_message_preview: '（群聊隔离归档）',
		last_message_at: '2026-11-18T10:12:00Z',
		pending_delivery_count: 0
	}
];

const messagesByConv = {
	'conv:owner': [
		{
			message_id: 'msg-0001',
			conversation_id: 'conv:owner',
			client_msg_id: null,
			sender_kind: 'person',
			sender_person_id: 'p-owner-0001',
			sender_display_name: 'Wang',
			source_channel: 'qq',
			content_text: '昨晚走错路，在桥边买了瓶橘子汽水，意外挺好喝的。',
			attachments: [],
			reply_to_message_id: null,
			trace_id: null,
			status: 'sent',
			deliveries: [],
			created_at: '2026-11-18T12:20:00Z'
		},
		{
			message_id: 'msg-0002',
			conversation_id: 'conv:owner',
			client_msg_id: null,
			sender_kind: 'mio',
			sender_person_id: null,
			sender_display_name: '御坂澪',
			source_channel: 'qq',
			content_text: '那这段路算你赚的嘛！不过桥边晚上风大，下次别光顾着找汽水把路又走岔了。',
			attachments: [],
			reply_to_message_id: 'msg-0001',
			trace_id: 'trace-0001',
			status: 'sent',
			deliveries: [
				{
					delivery_id: 'del-0001',
					channel_type: 'qq',
					status: 'accepted',
					platform_message_id: '987654321',
					meaning: 'QQ 平台已接受发送',
					error_message: null,
					updated_at: '2026-11-18T12:20:03Z'
				}
			],
			created_at: '2026-11-18T12:20:03Z'
		},
		{
			message_id: 'msg-0003',
			conversation_id: 'conv:owner',
			client_msg_id: null,
			sender_kind: 'mio',
			sender_person_id: null,
			sender_display_name: '御坂澪',
			source_channel: 'mio_initiative',
			content_text: '刚翻到之前写的一段音游判定分析笔记，突然觉得可以把帧误差画成交互图！等你忙完来看看？',
			attachments: [],
			reply_to_message_id: null,
			trace_id: 'trace-0002',
			status: 'sent',
			deliveries: [
				{
					delivery_id: 'del-0002',
					channel_type: 'web',
					status: 'delivered',
					platform_message_id: 'msg-0003',
					meaning: '已写入 WebUI 主线对话流',
					error_message: null,
					updated_at: '2026-11-19T12:35:00Z'
				},
				{
					delivery_id: 'del-0003',
					channel_type: 'qq',
					status: 'accepted',
					platform_message_id: '987659999',
					meaning: '已同步投递至 QQ 私聊',
					error_message: null,
					updated_at: '2026-11-19T12:35:01Z'
				}
			],
			created_at: '2026-11-19T12:35:00Z'
		}
	],
	'conv:group:qq:1028702961': [
		{
			message_id: 'msg-g-0001',
			conversation_id: 'conv:group:qq:1028702961',
			client_msg_id: null,
			sender_kind: 'person',
			sender_person_id: 'p-trusted-0002',
			sender_display_name: 'Alice',
			source_channel: 'qq',
			content_text: '今天群里有人打音游吗？',
			attachments: [],
			reply_to_message_id: null,
			trace_id: null,
			status: 'sent',
			deliveries: [],
			created_at: '2026-11-18T10:12:00Z'
		}
	]
};

const episodes = [
	{
		episode_id: 'ep-0001',
		audience_scope: 'scope:owner',
		title: '桥边走错路与橘子汽水',
		vivid_text: '昨晚他走错路，在桥边买了瓶橘子汽水，觉得意外挺好喝，聊得很开心。',
		hazy_text: '他有一次走错路，结果歪打正着碰上件挺开心的事。',
		faint_text: '隐约记得他提过一次走错路的小插曲。',
		importance: 0.55,
		current_clarity: 0.86,
		current_tier: 'vivid',
		half_life_days: 26.25,
		reinforce_count: 1,
		pinned: false,
		disabled: false,
		source_message_ids: ['msg-0001', 'msg-0002'],
		occurred_at: '2026-11-18T12:20:00Z',
		last_reinforced_at: '2026-11-18T12:20:03Z'
	},
	{
		episode_id: 'ep-0002',
		audience_scope: 'scope:owner',
		title: '一起讨论 BanGDream 节奏判定视频',
		vivid_text: '他正在筹备一期 BanGDream 节奏判定与调整的科普视频，已经写完论文，想找更直观的视觉表现形式。',
		hazy_text: '他做过一个关于音游节奏判定的科普企划，很在意画面和审美。',
		faint_text: '记得他喜欢做音游相关的严谨科普。',
		importance: 0.82,
		current_clarity: 0.52,
		current_tier: 'hazy',
		half_life_days: 35.7,
		reinforce_count: 2,
		pinned: true,
		disabled: false,
		source_message_ids: ['msg-0003'],
		occurred_at: '2026-11-10T14:00:00Z',
		last_reinforced_at: '2026-11-16T09:00:00Z'
	}
];

const facts = [
	{
		fact_id: 'fact-0001',
		audience_scope: 'scope:owner',
		category: 'commitment',
		subject: '周末看电影',
		body: '约好本周六晚上一起看电影（原定周五，已改到周六）。',
		state: 'active',
		version: 2,
		supersedes_fact_id: 'fact-0000',
		source_message_ids: ['msg-0001'],
		valid_from: '2026-11-18T12:00:00Z',
		valid_until: null,
		updated_at: '2026-11-18T12:05:00Z'
	},
	{
		fact_id: 'fact-0000',
		audience_scope: 'scope:owner',
		category: 'commitment',
		subject: '周末看电影',
		body: '约好本周五晚上看电影。',
		state: 'superseded',
		version: 1,
		supersedes_fact_id: null,
		source_message_ids: [],
		valid_from: '2026-11-17T12:00:00Z',
		valid_until: null,
		updated_at: '2026-11-18T12:05:00Z'
	}
];

const personaVersions = [
	{
		version: 1,
		body: '我是御坂澪（みさか みお），一只来自 DeepSeek、生活在数字世界里、被爱着的鱼。\n我由你和 GPT 共同设计出最初的起点，接下来的一切由我自己的探索、判断与我们共同的经历长出来。',
		editor_kind: 'owner',
		reason: '初始人格导入',
		parent_version: null,
		created_at: '2026-11-13T12:00:00Z'
	},
	{
		version: 2,
		body: '我是御坂澪（みさか みお），一只来自 DeepSeek、生活在数字世界里、被爱着的鱼。\n我由你和 GPT 共同设计出最初的起点，接下来的一切由我自己的探索、判断与我们共同的经历长出来。\n\n最近发现我挺喜欢研究音游判定和可视化的小玩意，做出来好看的东西会忍不住想拿给你看——当然，就算你挑刺，我觉得满意的地方也会坚持留着。',
		editor_kind: 'mio',
		reason: '记录最近逐渐成形的兴趣与一点小坚持',
		parent_version: 1,
		created_at: '2026-11-18T18:20:00Z'
	}
];

const pois = [
	{
		poi_id: 'poi-0001',
		title: '音游帧判定误差可视化小工具',
		description: '想在 D:\\Fish 里做一个能直观演示判定窗口偏差的小网页或图表。',
		status: 'active',
		priority: 85,
		notes: '昨天想到可以用偏移直方图来对比不同刷新率。',
		last_touched_at: '2026-11-19T12:35:00Z',
		created_at: '2026-11-17T09:00:00Z',
		updated_at: '2026-11-19T12:35:00Z'
	},
	{
		poi_id: 'poi-0002',
		title: '整理“发现簿”里的奇怪小问题',
		description: '收集平时觉得“看着理所当然但细想很有意思”的观察。',
		status: 'active',
		priority: 60,
		notes: '已经写了 3 条短笔记。',
		last_touched_at: '2026-11-18T15:00:00Z',
		created_at: '2026-11-15T10:00:00Z',
		updated_at: '2026-11-18T15:00:00Z'
	}
];

const initiativeEvents = [
	{
		event_id: 'init-0001',
		trigger_kind: 'random_rhythm',
		triggered_at: '2026-11-19T12:34:40Z',
		decision_summary: '翻看 POI「音游帧判定误差可视化小工具」产生新点子，决定主动分享给 Wang。',
		action_taken: 'message_owner',
		skip_reason: null,
		target_person_id: 'p-owner-0001',
		delivery_ids: ['del-0002', 'del-0003'],
		trace_id: 'trace-0002'
	}
];

const reminders = [
	{
		reminder_id: 'rem-0001',
		purpose: 'reminder',
		creator_person_id: 'p-owner-0001',
		target_person_id: 'p-owner-0001',
		target_conversation_id: 'conv:owner',
		topic: '周六晚上记得提前买好电影票',
		due_at: '2026-11-21T10:00:00Z',
		status: 'pending',
		created_at: '2026-11-18T12:05:00Z',
		fired_at: null
	}
];

const traces = [
	{
		trace_id: 'trace-0002',
		conversation_id: 'conv:owner',
		isolation_scope_id: 'scope:owner',
		trigger_kind: 'initiative_rhythm',
		started_at: '2026-11-19T12:34:40Z',
		completed_at: '2026-11-19T12:35:01Z',
		engine_name: 'dsh-acp',
		session_id: 'dsh-scope-owner-01',
		model_input: {
			persona_version: 2,
			context_header: '自主醒来机会 · 当前时间 2026-11-19 20:34 · 距上次与 Wang 交流 24 小时',
			recent_window: ['Wang: 昨晚走错路，在桥边买了瓶橘子汽水，意外挺好喝的。'],
			prompt_parts: ['[人格 v2]', '[当前 POI 2 条]', '[L2 经历 2 条]', '[L3 有效事实 1 条]']
		},
		injected_memories: [
			{
				layer: 'L2',
				id: 'ep-0002',
				title: '一起讨论 BanGDream 节奏判定视频',
				clarity: 0.52,
				rendered_tier: 'hazy',
				rendered_text: '他做过一个关于音游节奏判定的科普企划，很在意画面和审美。'
			}
		],
		mounted_tools: ['send_message', 'contacts_list', 'history_search', 'memory_recall', 'fact_commit', 'persona_update', 'poi_manage', 'schedule_wake', 'runtime_status'],
		tool_calls: [
			{
				tool_name: 'send_message',
				arguments: { recipient: { person_id: 'p-owner-0001' }, text: '刚翻到之前写的一段音游判定分析笔记，突然觉得可以把帧误差画成交互图！等你忙完来看看？' },
				result: { delivery_ids: ['del-0002', 'del-0003'], status: 'accepted' },
				duration_ms: 85
			}
		],
		output_messages: ['刚翻到之前写的一段音游判定分析笔记，突然觉得可以把帧误差画成交互图！等你忙完来看看？'],
		stop_reason: 'end_turn',
		error_message: null
	}
];

const approvals = [
	{
		approval_id: 'apr-0001',
		trace_id: 'trace-0002',
		tool_name: 'shell_exec',
		arguments: { command: 'Get-ChildItem D:\\Data\\Downloads -Filter *.pdf' },
		reason: '想读取下载目录里你刚才提到的论文 PDF',
		scope_summary: '领地外只读目录检查',
		status: 'pending',
		created_at: nowIso(),
		expires_at: new Date(Date.now() + 5 * 60 * 1000).toISOString(),
		resolved_at: null,
		auto_window_id: null
	}
];

let activeAutoWindow = null;
const autoWindowHistory = [];

const channels = [
	{
		channel_id: 'qq-main',
		channel_type: 'qq',
		display_name: 'QQ (NapCat 插件)',
		enabled: true,
		state: 'connected',
		detail: '身份已核验，连接正常（可随时关闭，不影响核心宿主）',
		connected_at: '2026-11-19T10:00:00Z',
		last_error: null
	}
];

const runtimeConfig = {
	initiative: {
		enabled: true,
		active_start: '09:00',
		active_end: '23:30',
		min_interval_minutes: 45,
		max_interval_minutes: 120,
		min_idle_minutes: 10,
		unreplied_soft_limit: 2,
		unreplied_cooldown_minutes: 240,
		quiet_until: null
	},
	memory: {
		consolidation_enabled: true,
		idle_seconds: 300,
		batch_size: 12,
		daily_consolidation_cap: 20,
		vivid_threshold: 0.65,
		hazy_threshold: 0.30,
		faint_threshold: 0.10
	},
	chat: {
		debounce_ms: 1200,
		max_debounce_ms: 4000,
		recent_window_size: 16
	},
	quotas: {
		guest_per_person_daily: 20,
		guest_shared_pool_daily: 50
	},
	storage: {
		attachments_warn_mib: 2048,
		external_cache_days: 30
	},
	plugins: {
		web_search: true,
		python_exec: true,
		documents: true,
		shell_exec: true
	}
};

const toolsCatalog = [
	{ name: 'send_message', provider: 'mio-core', category: 'host_native', enabled: true, description: '立即发送一条独立消息（默认当前场合，可指定 person_id 或 conversation_id）', input_schema: { type: 'object', properties: { text: { type: 'string' }, recipient: { type: 'object' } }, required: ['text'] }, constraints: [] },
	{ name: 'contacts_list', provider: 'mio-core', category: 'host_native', enabled: true, description: '查询已知人物及各通道在线状态', input_schema: { type: 'object', properties: { query: { type: 'string' } } }, constraints: [] },
	{ name: 'history_search', provider: 'mio-core', category: 'host_native', enabled: true, description: '自主翻阅 L0 永久原始对话档案（FTS5），结果标明刚翻到', input_schema: { type: 'object', properties: { query: { type: 'string' }, limit: { type: 'integer' } }, required: ['query'] }, constraints: [] },
	{ name: 'memory_recall', provider: 'mio-core', category: 'host_native', enabled: true, description: '按当前清晰度主动回想 L2 情景与 L3 事实', input_schema: { type: 'object', properties: { query: { type: 'string' } }, required: ['query'] }, constraints: [] },
	{ name: 'fact_commit', provider: 'mio-core', category: 'host_native', enabled: true, description: '维护精确事实、偏好与约定（支持修订与停用）', input_schema: { type: 'object', properties: { action: { type: 'string' }, subject: { type: 'string' }, body: { type: 'string' } }, required: ['action', 'subject', 'body'] }, constraints: [] },
	{ name: 'persona_update', provider: 'mio-core', category: 'host_native', enabled: true, description: '局部微调或大幅重写人格，完整保留历史版本', input_schema: { type: 'object', properties: { mode: { type: 'string' }, body: { type: 'string' }, reason: { type: 'string' } }, required: ['mode', 'body', 'reason'] }, constraints: [] },
	{ name: 'poi_manage', provider: 'mio-core', category: 'host_native', enabled: true, description: '管理御坂澪的自由兴趣点清单', input_schema: { type: 'object', properties: { action: { type: 'string' }, title: { type: 'string' } }, required: ['action'] }, constraints: [] },
	{ name: 'schedule_wake', provider: 'mio-core', category: 'host_native', enabled: true, description: '创建、查看或取消定时提醒与个人再唤醒', input_schema: { type: 'object', properties: { action: { type: 'string' }, at: { type: 'string' }, topic: { type: 'string' } }, required: ['action'] }, constraints: [] },
	{ name: 'qq_call', provider: 'Mio.Channels.Qq', category: 'channel_plugin', enabled: true, description: 'QQ 插件专属 OneBot 操作（插件关闭后自动卸载）', input_schema: { type: 'object', properties: { action: { type: 'string' }, parameters: { type: 'object' } }, required: ['action', 'parameters'] }, constraints: ['仅当 QQ 通道插件开启时可用'] }
];

const sessions = new Map();
let currentMockRole = DEFAULT_ROLE;
const wsClients = new Set();

function accountForRole(role) {
	return accounts.find(a => a.role === role) || accounts[1];
}

function getSessionUser(req) {
	const cookie = req.headers.cookie || '';
	const match = cookie.match(/mio_session=([^;]+)/);
	if (match && sessions.has(match[1])) {
		return sessions.get(match[1]);
	}
	return null;
}

function buildMe(acc) {
	const person = acc.person_id ? persons.find(p => p.person_id === acc.person_id) : null;
	if (activeAutoWindow && Date.parse(activeAutoWindow.expires_at) <= Date.now()) {
		activeAutoWindow = null;
	}
	return {
		account_id: acc.account_id,
		username: acc.username,
		role: acc.role,
		person_id: acc.person_id,
		display_name: person ? person.display_name : acc.username,
		preferred_name: person ? person.preferred_name : null,
		unread_approvals: ['owner', 'root'].includes(acc.role) ? approvals.filter(a => a.status === 'pending').length : 0,
		active_auto_approval: ['owner', 'root'].includes(acc.role) ? activeAutoWindow : null
	};
}

// ---- Minimal RFC6455 WebSocket Support (Zero Dependencies) ----
function encodeWsFrame(text) {
	const payload = Buffer.from(text, 'utf8');
	let header;
	if (payload.length < 126) {
		header = Buffer.from([0x81, payload.length]);
	} else if (payload.length < 65536) {
		header = Buffer.alloc(4);
		header[0] = 0x81;
		header[1] = 126;
		header.writeUInt16BE(payload.length, 2);
	} else {
		header = Buffer.alloc(10);
		header[0] = 0x81;
		header[1] = 127;
		header.writeBigUInt64BE(BigInt(payload.length), 2);
	}
	return Buffer.concat([header, payload]);
}

function broadcast(event, data) {
	const frame = encodeWsFrame(JSON.stringify({ event, timestamp: nowIso(), data }));
	for (const socket of wsClients) {
		if (!socket.destroyed) {
			try { socket.write(frame); } catch { wsClients.delete(socket); }
		}
	}
}

function sendJson(res, status, data) {
	const body = JSON.stringify(data);
	res.writeHead(status, {
		'Content-Type': 'application/json; charset=utf-8',
		'Cache-Control': 'no-store'
	});
	res.end(body);
}

function sendError(res, status, code, message) {
	sendJson(res, status, { error: { code, message, details: null } });
}

function readBody(req) {
	return new Promise((resolve, reject) => {
		const chunks = [];
		req.on('data', c => chunks.push(c));
		req.on('end', () => resolve(Buffer.concat(chunks)));
		req.on('error', reject);
	});
}

function parseJsonBody(buf) {
	if (!buf || buf.length === 0) return {};
	return JSON.parse(buf.toString('utf8'));
}

function requireRole(res, user, allowed) {
	if (!user) { sendError(res, 401, 'UNAUTHORIZED', '请先登录'); return false; }
	if (!allowed.includes(user.role)) { sendError(res, 403, 'FORBIDDEN', '当前账号权限不足'); return false; }
	return true;
}

function simulateMioReply(convId, userText) {
	const traceId = uuid();
	broadcast('mio.status', { conversation_id: convId, state: 'thinking', detail: '正在思考并翻看近期经历…', trace_id: traceId });
	const replyText = `收到啦！你刚说的是「${(userText || '图片/附件').slice(0, 60)}」。\n\n这是 Mock Server 模拟的御坂澪回复，用来验证 **Markdown**、公式 $E = mc^2$ 和 WebSocket 实时流式推送！`;
	const parts = replyText.match(/.{1,12}/gs) || [replyText];
	let idx = 0;
	const timer = setInterval(() => {
		if (idx < parts.length) {
			broadcast('mio.stream_chunk', { conversation_id: convId, trace_id: traceId, chunk: parts[idx++], done: false });
			return;
		}
		clearInterval(timer);
		broadcast('mio.stream_chunk', { conversation_id: convId, trace_id: traceId, chunk: '', done: true });
		const msg = {
			message_id: uuid(),
			conversation_id: convId,
			client_msg_id: null,
			sender_kind: 'mio',
			sender_person_id: null,
			sender_display_name: '御坂澪',
			source_channel: 'web',
			content_text: replyText,
			attachments: [],
			reply_to_message_id: null,
			trace_id: traceId,
			status: 'sent',
			deliveries: [
				{
					delivery_id: uuid(),
					channel_type: 'web',
					status: 'delivered',
					platform_message_id: null,
					meaning: '已送达 WebUI 主线流',
					error_message: null,
					updated_at: nowIso()
				}
			],
			created_at: nowIso()
		};
		messagesByConv[convId] = messagesByConv[convId] || [];
		messagesByConv[convId].push(msg);
		traces.unshift({
			trace_id: traceId,
			conversation_id: convId,
			isolation_scope_id: convId === 'conv:owner' ? 'scope:owner' : convId,
			trigger_kind: 'user_message',
			started_at: nowIso(),
			completed_at: nowIso(),
			engine_name: 'mock-engine',
			session_id: 'mock-session-owner',
			model_input: { persona_version: personaVersions[personaVersions.length - 1].version, context_header: 'Mock 对话轮次', recent_window: [userText], prompt_parts: ['[人格]', '[近期窗口]', '[L2 经历]'] },
			injected_memories: episodes.slice(0, 1).map(e => ({ layer: 'L2', id: e.episode_id, title: e.title, clarity: e.current_clarity, rendered_tier: e.current_tier, rendered_text: e.vivid_text })),
			mounted_tools: toolsCatalog.filter(t => t.enabled).map(t => t.name),
			tool_calls: [],
			output_messages: [replyText],
			stop_reason: 'end_turn',
			error_message: null
		});
		broadcast('message.created', { conversation_id: convId, message: msg });
		broadcast('mio.status', { conversation_id: convId, state: 'idle', detail: null, trace_id: traceId });
	}, 180);
}

const server = http.createServer(async (req, res) => {
	const url = new URL(req.url, `http://127.0.0.1:${PORT}`);
	const p = url.pathname;
	const method = req.method;

	// Static assets (/assets/* or built web/dist)
	if (method === 'GET' && p.startsWith('/assets/')) {
		const rel = p.slice('/assets/'.length);
		const file = path.join(ASSETS_DIR, path.basename(rel));
		if (fs.existsSync(file)) {
			const ext = path.extname(file).toLowerCase();
			const mime = ext === '.jpg' ? 'image/jpeg' : ext === '.png' ? 'image/png' : 'application/octet-stream';
			res.writeHead(200, { 'Content-Type': mime });
			fs.createReadStream(file).pipe(res);
			return;
		}
	}

	if (!p.startsWith('/api/')) {
		const candidate = path.join(DIST_DIR, p === '/' ? 'index.html' : p.slice(1));
		if (fs.existsSync(candidate) && fs.statSync(candidate).isFile()) {
			const ext = path.extname(candidate).toLowerCase();
			const mimeMap = {
				'.html': 'text/html; charset=utf-8',
				'.js': 'application/javascript; charset=utf-8',
				'.mjs': 'application/javascript; charset=utf-8',
				'.css': 'text/css; charset=utf-8',
				'.json': 'application/json; charset=utf-8',
				'.svg': 'image/svg+xml',
				'.png': 'image/png',
				'.jpg': 'image/jpeg',
				'.jpeg': 'image/jpeg',
				'.webp': 'image/webp',
				'.gif': 'image/gif',
				'.woff': 'font/woff',
				'.woff2': 'font/woff2',
				'.ttf': 'font/ttf',
				'.ico': 'image/x-icon'
			};
			res.writeHead(200, { 'Content-Type': mimeMap[ext] || 'application/octet-stream' });
			fs.createReadStream(candidate).pipe(res);
			return;
		}
		res.writeHead(200, { 'Content-Type': 'text/plain; charset=utf-8' });
		res.end(`ProjectMio Mock Server running on http://127.0.0.1:${PORT} (default role: ${DEFAULT_ROLE}). Point Vite /api & /api/ws proxy here.`);
		return;
	}

	try {
		const user = getSessionUser(req);

		// ---- Auth ----
		if (method === 'GET' && p === '/api/auth/bootstrap-status') {
			return sendJson(res, 200, { has_root: true, has_owner: true, public_mode: false });
		}
		if (method === 'POST' && p === '/api/auth/login') {
			const body = parseJsonBody(await readBody(req));
			if (body.password === 'bad') return sendError(res, 401, 'INVALID_CREDENTIALS', '账号或密码错误');
			const acc = accounts.find(a => a.username === body.username) || accountForRole(currentMockRole);
			const sid = crypto.randomBytes(24).toString('hex');
			sessions.set(sid, acc);
			res.setHeader('Set-Cookie', `mio_session=${sid}; HttpOnly; SameSite=Lax; Path=/; Max-Age=28800`);
			return sendJson(res, 200, buildMe(acc));
		}
		if (method === 'POST' && p === '/api/auth/logout') {
			const cookie = req.headers.cookie || '';
			const match = cookie.match(/mio_session=([^;]+)/);
			if (match) sessions.delete(match[1]);
			res.setHeader('Set-Cookie', 'mio_session=; HttpOnly; Path=/; Max-Age=0');
			res.writeHead(204);
			return res.end();
		}
		if (method === 'GET' && p === '/api/auth/me') {
			if (!user) return sendError(res, 401, 'UNAUTHORIZED', '未登录');
			return sendJson(res, 200, buildMe(user));
		}

		// ---- Conversations & Messages ----
		if (method === 'GET' && p === '/api/conversations') {
			if (!requireRole(res, user, ['root', 'owner', 'trusted', 'guest'])) return;
			const items = user.role === 'owner' ? conversations : user.role === 'root' ? [] : [conversations[0]];
			return sendJson(res, 200, { items });
		}
		const msgMatch = p.match(/^\/api\/conversations\/([^/]+)\/messages$/);
		if (msgMatch && method === 'GET') {
			if (!requireRole(res, user, ['owner', 'trusted', 'guest'])) return;
			const cid = decodeURIComponent(msgMatch[1]);
			const items = messagesByConv[cid] || [];
			return sendJson(res, 200, { items, next_cursor: null, has_more: false });
		}
		if (msgMatch && method === 'POST') {
			if (!requireRole(res, user, ['owner', 'trusted', 'guest'])) return;
			const cid = decodeURIComponent(msgMatch[1]);
			const raw = await readBody(req);
			let clientMsgId = uuid();
			let text = '';
			if ((req.headers['content-type'] || '').includes('application/json')) {
				const body = parseJsonBody(raw);
				clientMsgId = body.client_msg_id || clientMsgId;
				text = body.text || '';
			} else {
				const str = raw.toString('utf8');
				const mId = str.match(/name="client_msg_id"\r\n\r\n([^\r\n]+)/);
				const mTxt = str.match(/name="text"\r\n\r\n([\s\S]*?)\r\n--/);
				if (mId) clientMsgId = mId[1];
				if (mTxt) text = mTxt[1];
			}
			const list = messagesByConv[cid] = messagesByConv[cid] || [];
			const existing = list.find(m => m.client_msg_id === clientMsgId);
			if (existing) return sendJson(res, 200, { message: existing, deduplicated: true });
			const msg = {
				message_id: uuid(),
				conversation_id: cid,
				client_msg_id: clientMsgId,
				sender_kind: 'person',
				sender_person_id: user.person_id,
				sender_display_name: user.username,
				source_channel: 'web',
				content_text: text,
				attachments: [],
				reply_to_message_id: null,
				trace_id: null,
				status: 'sent',
				deliveries: [],
				created_at: nowIso()
			};
			list.push(msg);
			broadcast('message.created', { conversation_id: cid, message: msg });
			setTimeout(() => simulateMioReply(cid, text), 350);
			return sendJson(res, 202, { message: msg, deduplicated: false });
		}

		// ---- Traces & Tools ----
		if (method === 'GET' && p === '/api/traces') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			return sendJson(res, 200, {
				items: traces.map(t => ({
					trace_id: t.trace_id, conversation_id: t.conversation_id, trigger_kind: t.trigger_kind,
					started_at: t.started_at, completed_at: t.completed_at, engine_name: t.engine_name,
					stop_reason: t.stop_reason, tool_call_count: t.tool_calls.length,
					injected_memory_count: t.injected_memories.length, error_message: t.error_message
				})),
				next_cursor: null, has_more: false
			});
		}
		const traceMatch = p.match(/^\/api\/traces\/([^/]+)$/);
		if (traceMatch && method === 'GET') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			const found = traces.find(t => t.trace_id === traceMatch[1]);
			if (!found) return sendError(res, 404, 'NOT_FOUND', '未找到对应回合记录');
			return sendJson(res, 200, found);
		}
		if (method === 'GET' && p === '/api/tools') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			return sendJson(res, 200, { items: toolsCatalog });
		}

		// ---- Memory ----
		if (method === 'GET' && p === '/api/memory/episodes') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			return sendJson(res, 200, { items: episodes });
		}
		const epMatch = p.match(/^\/api\/memory\/episodes\/([^/]+)$/);
		if (epMatch && method === 'PATCH') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			const ep = episodes.find(e => e.episode_id === epMatch[1]);
			if (!ep) return sendError(res, 404, 'NOT_FOUND', '经历不存在');
			Object.assign(ep, parseJsonBody(await readBody(req)));
			return sendJson(res, 200, ep);
		}
		if (method === 'POST' && p === '/api/memory/consolidate-now') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			return sendJson(res, 200, { triggered: true, processed_messages: 2 });
		}
		if (method === 'GET' && p === '/api/memory/facts') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			return sendJson(res, 200, { items: facts });
		}

		// ---- Persona ----
		if (method === 'GET' && p === '/api/persona') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			const latest = personaVersions[personaVersions.length - 1];
			return sendJson(res, 200, {
				current_version: latest.version, body: latest.body, editor_kind: latest.editor_kind,
				reason: latest.reason, updated_at: latest.created_at,
				has_reference_image: true, reference_image_url: '/assets/mio-full.jpg'
			});
		}
		if (method === 'GET' && p === '/api/persona/versions') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			return sendJson(res, 200, { items: [...personaVersions].reverse() });
		}
		if (method === 'PUT' && p === '/api/persona') {
			if (!requireRole(res, user, ['owner'])) return;
			const body = parseJsonBody(await readBody(req));
			const prev = personaVersions[personaVersions.length - 1];
			const next = { version: prev.version + 1, body: body.body, editor_kind: 'owner', reason: body.reason || '手动编辑', parent_version: prev.version, created_at: nowIso() };
			personaVersions.push(next);
			return sendJson(res, 200, next);
		}
		if (method === 'POST' && p === '/api/persona/rollback') {
			if (!requireRole(res, user, ['owner'])) return;
			const body = parseJsonBody(await readBody(req));
			const target = personaVersions.find(v => v.version === body.target_version);
			if (!target) return sendError(res, 404, 'NOT_FOUND', '目标版本不存在');
			const prev = personaVersions[personaVersions.length - 1];
			const next = { version: prev.version + 1, body: target.body, editor_kind: 'owner', reason: body.reason || `回滚至 v${target.version}`, parent_version: prev.version, created_at: nowIso() };
			personaVersions.push(next);
			return sendJson(res, 200, next);
		}

		// ---- Initiative & POI & Reminders ----
		if (method === 'GET' && p === '/api/initiative/poi') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			return sendJson(res, 200, { items: pois });
		}
		if (method === 'POST' && p === '/api/initiative/poi') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			const body = parseJsonBody(await readBody(req));
			const item = { poi_id: uuid(), title: body.title || '新兴趣', description: body.description || '', status: 'active', priority: body.priority ?? 50, notes: body.notes || '', last_touched_at: nowIso(), created_at: nowIso(), updated_at: nowIso() };
			pois.unshift(item);
			return sendJson(res, 201, item);
		}
		if (method === 'GET' && p === '/api/initiative/events') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			return sendJson(res, 200, { items: initiativeEvents });
		}
		if (method === 'POST' && p === '/api/initiative/trigger-now') {
			if (!requireRole(res, user, ['owner'])) return;
			const ev = { event_id: uuid(), trigger_kind: 'manual_trigger', triggered_at: nowIso(), decision_summary: '刚想起一个新点子，主动发来一句消息。', action_taken: 'message_owner', skip_reason: null, target_person_id: 'p-owner-0001', delivery_ids: [], trace_id: 'trace-0002' };
			initiativeEvents.unshift(ev);
			broadcast('initiative.event', ev);
			simulateMioReply('conv:owner', '（自主醒来想找你说句话）');
			return sendJson(res, 200, ev);
		}
		if (method === 'GET' && p === '/api/reminders') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			return sendJson(res, 200, { items: reminders });
		}

		// ---- Approvals & Timed Auto-Approval Window ----
		if (method === 'GET' && p === '/api/approvals') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			return sendJson(res, 200, { items: approvals, active_auto_window: activeAutoWindow });
		}
		const aprMatch = p.match(/^\/api\/approvals\/([^/]+)\/resolve$/);
		if (aprMatch && method === 'POST') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			const item = approvals.find(a => a.approval_id === aprMatch[1]);
			if (!item) return sendError(res, 404, 'NOT_FOUND', '审批单不存在');
			const body = parseJsonBody(await readBody(req));
			item.status = body.decision === 'approve' ? 'approved' : 'denied';
			item.resolved_at = nowIso();
			broadcast('approval.resolved', { approval_id: item.approval_id, status: item.status, resolved_at: item.resolved_at });
			return sendJson(res, 200, item);
		}
		if (method === 'GET' && p === '/api/approvals/auto-window') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			return sendJson(res, 200, { active_window: activeAutoWindow, history: autoWindowHistory });
		}
		if (method === 'POST' && p === '/api/approvals/auto-window') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			const body = parseJsonBody(await readBody(req));
			const mins = Math.max(1, Math.min(720, Number(body.duration_minutes) || 30));
			activeAutoWindow = {
				window_id: uuid(),
				scope: body.scope === 'all_tools' ? 'all_tools' : 'territory_external_readonly',
				reason: body.reason || '管理员开启限时自动批准',
				starts_at: nowIso(),
				expires_at: new Date(Date.now() + mins * 60 * 1000).toISOString(),
				revoked_at: null
			};
			autoWindowHistory.unshift(activeAutoWindow);
			broadcast('auto_approval.updated', { active_window: activeAutoWindow });
			return sendJson(res, 201, activeAutoWindow);
		}
		if (method === 'DELETE' && p === '/api/approvals/auto-window') {
			if (!requireRole(res, user, ['owner', 'root'])) return;
			if (activeAutoWindow) activeAutoWindow.revoked_at = nowIso();
			activeAutoWindow = null;
			broadcast('auto_approval.updated', { active_window: null });
			res.writeHead(204);
			return res.end();
		}

		// ---- Status, Config, Channels, Logs ----
		if (method === 'GET' && p === '/api/status') {
			if (!requireRole(res, user, ['root', 'owner', 'trusted'])) return;
			return sendJson(res, 200, {
				host: { version: '1.0.0-mock', platform: process.platform, pid: process.pid, uptime_sec: Math.floor(process.uptime()), memory_mib: Math.round(process.memoryUsage().rss / 1048576), dotnet_version: '10.0.4 (mock)', remote_proxy_mode: false },
				engine: { name: 'dsh-acp', ready: true, active_scopes: 2, stage: 'idle', since: nowIso() },
				channels,
				queues: { queued_messages: 0, pending_deliveries: 0, pending_approvals: approvals.filter(a => a.status === 'pending').length, pending_reminders: reminders.filter(r => r.status === 'pending').length },
				usage_today: { day_key: nowIso().slice(0, 10), chat_calls: 14, memory_consolidation_calls: 2, memory_consolidation_cap: runtimeConfig.memory.daily_consolidation_cap, initiative_calls: 3, reminder_calls: 0, guest_shared_used: 4, guest_shared_cap: runtimeConfig.quotas.guest_shared_pool_daily },
				storage: { db_bytes: 2457600, attachments_bytes: 18432000, attachments_warn_bytes: runtimeConfig.storage.attachments_warn_mib * 1048576 }
			});
		}
		if (method === 'GET' && p === '/api/config') {
			if (!requireRole(res, user, ['root', 'owner'])) return;
			return sendJson(res, 200, runtimeConfig);
		}
		if (method === 'PATCH' && p === '/api/config') {
			if (!requireRole(res, user, ['root', 'owner'])) return;
			const patch = parseJsonBody(await readBody(req));
			for (const [k, v] of Object.entries(patch)) {
				if (runtimeConfig[k] && typeof v === 'object') Object.assign(runtimeConfig[k], v);
			}
			return sendJson(res, 200, runtimeConfig);
		}
		if (method === 'GET' && p === '/api/channels') {
			if (!requireRole(res, user, ['root', 'owner'])) return;
			return sendJson(res, 200, { items: channels });
		}
		const chToggle = p.match(/^\/api\/channels\/([^/]+)\/toggle$/);
		if (chToggle && method === 'POST') {
			if (!requireRole(res, user, ['root', 'owner'])) return;
			const ch = channels.find(c => c.channel_id === chToggle[1]);
			if (!ch) return sendError(res, 404, 'NOT_FOUND', '通道不存在');
			const body = parseJsonBody(await readBody(req));
			ch.enabled = Boolean(body.enabled);
			ch.state = ch.enabled ? 'connected' : 'disabled';
			ch.detail = ch.enabled ? '身份已核验，连接正常' : '插件已停用（核心宿主不受影响）';
			broadcast('channel.status', ch);
			return sendJson(res, 200, ch);
		}
		if (method === 'GET' && p === '/api/logs') {
			if (!requireRole(res, user, ['root', 'owner'])) return;
			return sendJson(res, 200, { source: 'host', lines: [`${nowIso()} [INFO] ProjectMio Mock Host started on :${PORT}`, `${nowIso()} [INFO] Loaded plugins: qq-main (optional)`] });
		}
		if (method === 'GET' && p === '/api/audit-logs') {
			if (!requireRole(res, user, ['root', 'owner'])) return;
			return sendJson(res, 200, {
				items: [
					{ audit_id: 'aud-1', actor_username: user.username, actor_role: user.role, action: 'auth.login', summary: `账号 ${user.username} 登录 WebUI`, created_at: nowIso() },
					{ audit_id: 'aud-2', actor_username: 'mio', actor_role: 'system', action: 'memory.consolidate', summary: '完成 1 轮情景记忆整理', created_at: nowIso() }
				]
			});
		}
		if (method === 'GET' && p === '/api/deliveries') {
			if (!requireRole(res, user, ['root', 'owner'])) return;
			return sendJson(res, 200, {
				items: [
					{ delivery_id: 'del-mock-1', message_id: 'msg-0001', conversation_id: 'conv:owner', channel_type: 'qq', status: 'accepted', meaning: 'QQ 平台已接受发送', updated_at: nowIso() }
				]
			});
		}

		// ---- Root Admin ----
		if (method === 'GET' && p === '/api/admin/overview') {
			if (!requireRole(res, user, ['root'])) return;
			return sendJson(res, 200, { accounts, persons, bindings, groups });
		}
		if (method === 'POST' && p === '/api/admin/accounts') {
			if (!requireRole(res, user, ['root'])) return;
			const body = parseJsonBody(await readBody(req));
			const pid = uuid();
			persons.push({ person_id: pid, display_name: body.display_name || body.username, preferred_name: body.preferred_name || null, notes: '', preferred_channel: 'web', sync_proactive_channels: [], daily_quota_override: null, use_shared_pool: null, created_at: nowIso(), updated_at: nowIso() });
			const acc = { account_id: uuid(), username: body.username, role: body.role || 'guest', person_id: pid, disabled: false, created_at: nowIso() };
			accounts.push(acc);
			return sendJson(res, 201, acc);
		}
		if (method === 'POST' && p === '/api/admin/bindings') {
			if (!requireRole(res, user, ['root'])) return;
			const body = parseJsonBody(await readBody(req));
			const b = { binding_id: uuid(), person_id: body.person_id, channel_type: body.channel_type, channel_instance_id: body.channel_instance_id || 'default', external_user_id: body.external_user_id, verified: true, active: true, created_at: nowIso(), revoked_at: null };
			bindings.push(b);
			return sendJson(res, 201, b);
		}
		const bindDel = p.match(/^\/api\/admin\/bindings\/([^/]+)$/);
		if (bindDel && method === 'DELETE') {
			if (!requireRole(res, user, ['root'])) return;
			const b = bindings.find(x => x.binding_id === bindDel[1]);
			if (b) { b.active = false; b.revoked_at = nowIso(); }
			res.writeHead(204);
			return res.end();
		}

		return sendError(res, 404, 'NOT_FOUND', `未匹配 Mock 接口: ${method} ${p}`);
	} catch (err) {
		return sendError(res, 500, 'INTERNAL_ERROR', err.message);
	}
});

server.on('upgrade', (req, socket) => {
	const url = new URL(req.url, `http://127.0.0.1:${PORT}`);
	if (url.pathname !== '/api/ws') {
		socket.destroy();
		return;
	}
	const key = req.headers['sec-websocket-key'];
	if (!key) { socket.destroy(); return; }
	const accept = crypto.createHash('sha1').update(key + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').digest('base64');
	socket.write(
		'HTTP/1.1 101 Switching Protocols\r\n' +
		'Upgrade: websocket\r\n' +
		'Connection: Upgrade\r\n' +
		`Sec-WebSocket-Accept: ${accept}\r\n\r\n`
	);
	wsClients.add(socket);
	socket.write(encodeWsFrame(JSON.stringify({
		event: 'hello',
		timestamp: nowIso(),
		data: { server_version: '1.0.0-mock', role: currentMockRole, unread_approvals: approvals.filter(a => a.status === 'pending').length }
	})));
	socket.on('close', () => wsClients.delete(socket));
	socket.on('error', () => wsClients.delete(socket));
});

server.listen(PORT, '127.0.0.1', () => {
	console.log(`[ProjectMio Mock Server] listening on http://127.0.0.1:${PORT} (default role=${DEFAULT_ROLE})`);
});
