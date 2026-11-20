'use strict';

(() => {
	const state = {
		me: null,
		view: 'chat',
		obsTab: 'traces',
		conversations: [],
		activeConv: null,
		messages: [],
		nextCursor: null,
		hasMore: false,
		pendingFiles: [],
		pendingClientId: null,
		ws: null,
		wsDelay: 1000,
		streamBuf: '',
		composing: false
	};

	const $ = id => document.getElementById(id);
	const h = (tag, props, ...children) => {
		const el = document.createElement(tag);
		if (props) {
			for (const [k, v] of Object.entries(props)) {
				if (k === 'class') el.className = v;
				else if (k.startsWith('on')) el.addEventListener(k.slice(2).toLowerCase(), v);
				else if (v !== null && v !== undefined) el.setAttribute(k, String(v));
			}
		}
		for (const c of children.flat()) {
			if (c === null || c === undefined) continue;
			el.appendChild(typeof c === 'string' || typeof c === 'number' ? document.createTextNode(String(c)) : c);
		}
		return el;
	};

	function toast(msg) {
		const el = $('toast');
		el.textContent = msg;
		el.classList.remove('hidden');
		clearTimeout(toast._t);
		toast._t = setTimeout(() => el.classList.add('hidden'), 2800);
	}

	async function api(url, opts = {}) {
		const res = await fetch(url, { credentials: 'same-origin', ...opts });
		if (res.status === 401) {
			showLogin();
			throw new Error('登录已失效，请重新登录');
		}
		if (res.status === 204) return null;
		const text = await res.text();
		let data = null;
		try { data = text ? JSON.parse(text) : null; } catch { data = text; }
		if (!res.ok) {
			const msg = data?.error?.message || `请求失败 (${res.status})`;
			throw new Error(msg);
		}
		return data;
	}

	const getJson = url => api(url);
	const postJson = (url, body) => api(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body ?? {}) });
	const patchJson = (url, body) => api(url, { method: 'PATCH', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body ?? {}) });
	const putJson = (url, body) => api(url, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body ?? {}) });
	const delReq = url => api(url, { method: 'DELETE' });

	function fmtTime(iso) {
		if (!iso) return '';
		try { return new Date(iso).toLocaleString('zh-CN', { hour12: false }); } catch { return iso; }
	}

	function channelBadge(src) {
		const map = { web: 'Web', qq: 'QQ', telegram: 'TG', mio_initiative: '主动', reminder: '提醒', system: '系统' };
		return map[src] || src || 'Web';
	}

	function renderSafeMarkdown(text) {
		const wrap = document.createElement('div');
		wrap.className = 'msg-body';
		const parts = String(text || '').split(/(```[\s\S]*?```)/g);
		for (const part of parts) {
			if (part.startsWith('```') && part.endsWith('```')) {
				const inner = part.slice(3, -3).replace(/^\w*\n/, '');
				wrap.appendChild(h('pre', null, inner));
			} else {
				wrap.appendChild(document.createTextNode(part));
			}
		}
		return wrap;
	}

	function showModal(title, obj) {
		$('modal-title').textContent = title;
		$('modal-pre').textContent = typeof obj === 'string' ? obj : JSON.stringify(obj, null, 2);
		$('modal-backdrop').classList.remove('hidden');
	}

	function showLogin() {
		if (state.ws) { try { state.ws.close(); } catch {} state.ws = null; }
		$('app-shell').classList.add('hidden');
		$('login-view').classList.remove('hidden');
	}

	async function boot() {
		try {
			state.me = await getJson('/api/auth/me');
			enterApp();
		} catch {
			showLogin();
		}
	}

	function buildNav() {
		const role = state.me.role;
		const items = [];
		if (role !== 'root') items.push({ id: 'chat', label: '对话' });
		if (role === 'owner' || role === 'root') {
			items.push({ id: 'observatory', label: '透明观测台' });
			items.push({ id: 'approvals', label: '审批中心', badge: state.me.unread_approvals || 0 });
		}
		if (role === 'owner' || role === 'root' || role === 'trusted') {
			items.push({ id: 'status', label: '系统与状态' });
		}
		if (role === 'root') {
			items.push({ id: 'admin', label: '账号管理' });
		}
		const nav = $('nav-list');
		nav.replaceChildren(...items.map(it => h('button', {
			class: `nav-item${state.view === it.id ? ' active' : ''}`,
			onClick: () => switchView(it.id)
		}, it.label, it.badge > 0 ? h('span', { class: 'badge warn' }, it.badge) : null)));
		if (!items.some(i => i.id === state.view) && items.length > 0) {
			switchView(items[0].id);
		}
	}

	function switchView(id) {
		state.view = id;
		document.querySelectorAll('.view').forEach(v => v.classList.toggle('active', v.id === `view-${id}`));
		buildNav();
		if (id === 'approvals') loadApprovals();
		else if (id === 'observatory') loadObservatory();
		else if (id === 'status') loadStatus();
		else if (id === 'admin') loadAdmin();
	}

	async function enterApp() {
		$('login-view').classList.add('hidden');
		$('app-shell').classList.remove('hidden');
		$('me-name').textContent = state.me.display_name || state.me.username;
		$('me-role').textContent = state.me.role;
		buildNav();
		connectWs();
		if (state.me.role !== 'root') {
			await loadConversations();
		}
		if (state.me.role === 'owner' || state.me.role === 'root') {
			checkPendingBanner();
		}
	}

	// ---- WebSocket ----
	function connectWs() {
		if (state.ws) { try { state.ws.close(); } catch {} }
		const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
		const ws = new WebSocket(`${proto}//${location.host}/api/ws`);
		state.ws = ws;
		ws.onopen = () => {
			state.wsDelay = 1000;
			$('ws-dot').className = 'dot online';
			$('mio-stage').textContent = '在线';
			ws._ping = setInterval(() => { if (ws.readyState === 1) ws.send(JSON.stringify({ type: 'ping' })); }, 25000);
		};
		ws.onmessage = ev => {
			try { handleWsEvent(JSON.parse(ev.data)); } catch {}
		};
		ws.onclose = () => {
			clearInterval(ws._ping);
			$('ws-dot').className = 'dot offline';
			$('mio-stage').textContent = '重连中…';
			setTimeout(() => { if (state.me) connectWs(); }, state.wsDelay);
			state.wsDelay = Math.min(state.wsDelay * 2, 15000);
		};
	}

	function handleWsEvent(pkt) {
		const { event, data } = pkt;
		if (event === 'mio.status') {
			const map = { idle: '在线 · 空闲', thinking: '思考中…', tool_running: `调用工具：${data.detail || ''}`, waiting_approval: '等待 WebUI 审批…', offline: '内核离线' };
			$('mio-stage').textContent = map[data.state] || data.state;
			$('ws-dot').className = `dot ${data.state === 'idle' ? 'online' : 'busy'}`;
			if (data.state === 'idle') {
				state.streamBuf = '';
				$('stream-bubble').classList.add('hidden');
			}
		} else if (event === 'mio.stream_chunk') {
			if (data.conversation_id === state.activeConv?.conversation_id) {
				if (data.done) {
					state.streamBuf = '';
					$('stream-bubble').classList.add('hidden');
				} else if (data.chunk) {
					state.streamBuf += data.chunk;
					$('stream-text').textContent = state.streamBuf;
					$('stream-bubble').classList.remove('hidden');
					scrollBottom();
				}
			}
		} else if (event === 'message.created') {
			if (data.conversation_id === state.activeConv?.conversation_id) {
				if (!state.messages.some(m => m.message_id === data.message.message_id)) {
					state.messages.push(data.message);
					renderMessages(true);
				}
			}
			loadConversations(true);
		} else if (event === 'message.updated' || event === 'delivery.updated') {
			const msg = state.messages.find(m => m.message_id === data.message_id);
			if (msg) {
				if (data.status && event === 'message.updated') msg.status = data.status;
				if (data.deliveries) msg.deliveries = data.deliveries;
				renderMessages(false);
			}
		} else if (event === 'approval.requested') {
			state.me.unread_approvals = (state.me.unread_approvals || 0) + 1;
			buildNav();
			showApprovalBanner(data);
			if (state.view === 'approvals') loadApprovals();
		} else if (event === 'approval.resolved' || event === 'auto_approval.updated') {
			checkPendingBanner();
			if (state.view === 'approvals') loadApprovals();
		} else if (event === 'initiative.event') {
			toast(`御坂澪自主活动：${data.action_taken}`);
			if (state.view === 'observatory' && state.obsTab === 'initiative') loadObservatory();
		}
	}

	// ---- Conversations & Messages ----
	async function loadConversations(quiet = false) {
		const res = await getJson('/api/conversations');
		state.conversations = res.items || [];
		const list = $('conv-list');
		list.replaceChildren(...state.conversations.map(c => h('div', {
			class: `conv-item${state.activeConv?.conversation_id === c.conversation_id ? ' active' : ''}`,
			onClick: () => selectConversation(c)
		}, h('div', { class: 'conv-title' }, c.title), h('div', { class: 'conv-preview' }, c.last_message_preview || '暂无消息'))));
		if (!quiet && !state.activeConv && state.conversations.length > 0) {
			await selectConversation(state.conversations[0]);
		}
	}

	async function selectConversation(conv) {
		state.activeConv = conv;
		$('chat-title').textContent = conv.title;
		$('chat-sub').textContent = conv.kind === 'owner_unified' ? '统一主线流（Web + QQ 等外部通道统一汇总）' : `隔离会话 · ${conv.channel_type || ''}${conv.can_send ? '' : '（只读归档）'}`;
		$('chat-form').classList.toggle('hidden', !conv.can_send);
		const res = await getJson(`/api/conversations/${encodeURIComponent(conv.conversation_id)}/messages?limit=50`);
		state.messages = res.items || [];
		state.nextCursor = res.next_cursor;
		state.hasMore = Boolean(res.has_more);
		$('load-older-btn').classList.toggle('hidden', !state.hasMore);
		renderMessages(true);
		loadConversations(true);
	}

	function renderMessages(scroll) {
		const box = $('chat-messages');
		box.replaceChildren(...state.messages.map(m => {
			const isMe = m.sender_kind === 'person';
			const meta = h('div', { class: 'msg-meta' },
				h('strong', null, m.sender_display_name || (isMe ? '我' : '御坂澪')),
				h('span', { class: 'badge' }, channelBadge(m.source_channel)),
				h('span', null, fmtTime(m.created_at)),
				m.trace_id && (state.me.role === 'owner' || state.me.role === 'root')
					? h('button', { class: 'trace-link', onClick: () => openTrace(m.trace_id) }, '查看回合透视')
					: null
			);
			const imgs = (m.attachments || []).filter(a => a.kind === 'image' && a.blob_available);
			const files = (m.attachments || []).filter(a => a.kind !== 'image' || !a.blob_available);
			const deliv = (m.deliveries || []).filter(d => d.channel_type !== 'web');
			return h('div', { class: `msg ${isMe ? 'me' : 'mio'}` },
				h('div', { class: 'bubble' },
					meta,
					m.content_text ? renderSafeMarkdown(m.content_text) : null,
					imgs.length > 0 ? h('div', { class: 'msg-images' }, imgs.map(a => h('img', { src: a.url, alt: a.original_name, onClick: () => window.open(a.url, '_blank') }))) : null,
					files.length > 0 ? h('div', { class: 'muted' }, files.map(a => `📎 ${a.original_name}${a.blob_available ? '' : '（原件已清理）'}`).join(' · ')) : null,
					deliv.length > 0 ? h('div', { class: 'muted' }, deliv.map(d => `[${d.channel_type}: ${d.status}]`).join(' ')) : null
				)
			);
		}));
		if (scroll) scrollBottom();
	}

	function scrollBottom() {
		const box = $('chat-messages');
		box.scrollTop = box.scrollHeight;
	}

	async function openTrace(traceId) {
		try {
			const detail = await getJson(`/api/traces/${encodeURIComponent(traceId)}`);
			showModal(`回合透视 · ${traceId}`, detail);
		} catch (e) { toast(e.message); }
	}

	function renderFilePreviews() {
		const wrap = $('file-preview');
		wrap.classList.toggle('hidden', state.pendingFiles.length === 0);
		wrap.replaceChildren(...state.pendingFiles.map((f, idx) => h('span', { class: 'file-chip' },
			`${f.name} (${Math.ceil(f.size / 1024)} KB)`,
			h('button', { type: 'button', class: 'btn small', onClick: () => { state.pendingFiles.splice(idx, 1); renderFilePreviews(); } }, '×')
		)));
	}

	async function sendMessage(ev) {
		ev.preventDefault();
		if (!state.activeConv) return;
		const text = $('chat-input').value.trim();
		if (!text && state.pendingFiles.length === 0) return;
		if (!state.pendingClientId) state.pendingClientId = crypto.randomUUID();
		$('send-btn').disabled = true;
		try {
			let res;
			if (state.pendingFiles.length > 0) {
				const fd = new FormData();
				fd.append('client_msg_id', state.pendingClientId);
				fd.append('text', text);
				for (const f of state.pendingFiles) fd.append('files', f, f.name);
				res = await api(`/api/conversations/${encodeURIComponent(state.activeConv.conversation_id)}/messages`, { method: 'POST', body: fd });
			} else {
				res = await postJson(`/api/conversations/${encodeURIComponent(state.activeConv.conversation_id)}/messages`, {
					client_msg_id: state.pendingClientId,
					text
				});
			}
			$('chat-input').value = '';
			state.pendingFiles = [];
			state.pendingClientId = null;
			renderFilePreviews();
			if (res?.message && !state.messages.some(m => m.message_id === res.message.message_id)) {
				state.messages.push(res.message);
				renderMessages(true);
			}
		} catch (e) {
			toast(`发送失败（已保留草稿，可直接重试）：${e.message}`);
		} finally {
			$('send-btn').disabled = false;
		}
	}

	// ---- Approvals ----
	async function checkPendingBanner() {
		try {
			const res = await getJson('/api/approvals?status=pending&limit=5');
			const pending = (res.items || []).filter(a => a.status === 'pending');
			state.me.unread_approvals = pending.length;
			buildNav();
			if (pending.length > 0) showApprovalBanner(pending[0]);
			else $('approval-banner').classList.add('hidden');
		} catch {}
	}

	function showApprovalBanner(apr) {
		const el = $('approval-banner');
		el.classList.remove('hidden');
		el.replaceChildren(
			h('div', null, h('strong', null, `⚠ 御坂澪请求权限：${apr.tool_name}`)),
			h('div', { class: 'muted' }, `${apr.scope_summary || ''} · ${apr.reason || ''}`),
			h('div', { class: 'form-row' },
				h('button', { class: 'btn primary small', onClick: () => resolveApproval(apr.approval_id, 'approve') }, '允许本次'),
				h('button', { class: 'btn danger small', onClick: () => resolveApproval(apr.approval_id, 'deny') }, '拒绝'),
				h('button', { class: 'btn small', onClick: () => showModal('审批参数', apr) }, '查看参数')
			)
		);
	}

	async function resolveApproval(id, decision) {
		try {
			await postJson(`/api/approvals/${encodeURIComponent(id)}/resolve`, { decision });
			toast(decision === 'approve' ? '已批准' : '已拒绝');
			await checkPendingBanner();
			if (state.view === 'approvals') await loadApprovals();
		} catch (e) { toast(e.message); }
	}

	async function loadApprovals() {
		const res = await getJson('/api/approvals?limit=50');
		const aw = res.active_auto_window;
		$('auto-window-status').textContent = aw
			? `已开启：${aw.scope}（截止 ${fmtTime(aw.expires_at)}）· ${aw.reason}`
			: '当前未开启限时自动批准窗口（所有领地外操作均需手动批准）。';
		$('aw-revoke-btn').classList.toggle('hidden', !aw);
		const list = $('approvals-list');
		list.replaceChildren(...(res.items || []).map(a => h('div', { class: 'item-row' },
			h('div', null,
				h('strong', null, a.tool_name), ' ',
				h('span', { class: `badge ${a.status === 'pending' ? 'warn' : a.status === 'denied' || a.status === 'expired' ? 'bad' : 'ok'}` }, a.status),
				h('div', { class: 'muted' }, `${a.reason} · ${fmtTime(a.created_at)}`)
			),
			h('div', { class: 'header-actions' },
				a.status === 'pending' ? h('button', { class: 'btn primary small', onClick: () => resolveApproval(a.approval_id, 'approve') }, '批准') : null,
				a.status === 'pending' ? h('button', { class: 'btn danger small', onClick: () => resolveApproval(a.approval_id, 'deny') }, '拒绝') : null,
				h('button', { class: 'btn small', onClick: () => showModal('审批详情', a) }, '详情')
			)
		)));
	}

	// ---- Observatory ----
	async function loadObservatory() {
		const box = $('obs-content');
		box.replaceChildren(h('div', { class: 'muted' }, '加载中…'));
		try {
			if (state.obsTab === 'traces') {
				const [tr, tl] = await Promise.all([getJson('/api/traces?limit=30'), getJson('/api/tools')]);
				box.replaceChildren(
					h('div', { class: 'card' }, h('h3', null, `当前已挂载真实工具（${(tl.items || []).length}）`),
						h('div', { class: 'header-actions' }, (tl.items || []).map(t => h('span', { class: 'badge', title: t.description }, `${t.name} (${t.provider})`)))),
					h('div', { class: 'card' }, h('h3', null, '近期模型回合（点击查看完整送入内容）'),
						...(tr.items || []).map(t => h('div', { class: 'item-row' },
							h('div', null,
								h('strong', null, `${t.trigger_kind} · ${t.engine_name}`), ' ',
								h('span', { class: 'badge' }, t.stop_reason || 'running'),
								h('div', { class: 'muted' }, `${fmtTime(t.started_at)} · 记忆 ${t.injected_memory_count} · 工具 ${t.tool_call_count}`)
							),
							h('button', { class: 'btn small', onClick: () => openTrace(t.trace_id) }, '透视输入')
						)))
				);
			} else if (state.obsTab === 'memory') {
				const [eps, facts] = await Promise.all([getJson('/api/memory/episodes?include_disabled=true'), getJson('/api/memory/facts?include_inactive=true')]);
				box.replaceChildren(
					h('div', { class: 'card' },
						h('div', { class: 'item-row' },
							h('h3', null, `L2 情景经历（${(eps.items || []).length}）`),
							h('button', { class: 'btn primary small', onClick: async () => { try { const r = await postJson('/api/memory/consolidate-now', { force: false }); toast(`整理完成：处理 ${r.processed_messages} 条消息`); loadObservatory(); } catch (e) { toast(e.message); } } }, '立即触发整理')
						),
						...(eps.items || []).map(e => h('div', { class: 'item-row' },
							h('div', null,
								h('strong', null, e.title), ' ',
								h('span', { class: 'badge' }, `${e.current_tier} (${Math.round((e.current_clarity || 0) * 100)}%)`),
								e.pinned ? h('span', { class: 'badge ok' }, '置顶') : null,
								e.disabled ? h('span', { class: 'badge bad' }, '已停用') : null,
								h('div', null, `清晰：${e.vivid_text}`),
								h('div', { class: 'muted' }, `模糊：${e.hazy_text} ｜ 印象：${e.faint_text}`)
							),
							h('div', { class: 'header-actions' },
								h('button', { class: 'btn small', onClick: async () => { await patchJson(`/api/memory/episodes/${e.episode_id}`, { pinned: !e.pinned }); loadObservatory(); } }, e.pinned ? '取消置顶' : '置顶'),
								h('button', { class: 'btn danger small', onClick: async () => { await patchJson(`/api/memory/episodes/${e.episode_id}`, { disabled: !e.disabled }); loadObservatory(); } }, e.disabled ? '恢复' : '停用')
							)
						))
					),
					h('div', { class: 'card' }, h('h3', null, `L3 精确事实与约定（${(facts.items || []).length}）`),
						...(facts.items || []).map(f => h('div', { class: 'item-row' },
							h('div', null, h('strong', null, `[${f.category}] ${f.subject}`), ' ', h('span', { class: `badge ${f.state === 'active' ? 'ok' : 'bad'}` }, f.state), h('div', null, f.body)),
							f.state !== 'superseded' ? h('button', { class: 'btn small', onClick: async () => { await patchJson(`/api/memory/facts/${f.fact_id}`, { state: f.state === 'active' ? 'disabled' : 'active' }); loadObservatory(); } }, f.state === 'active' ? '停用' : '启用') : null
						)))
				);
			} else if (state.obsTab === 'persona') {
				const [cur, vers] = await Promise.all([getJson('/api/persona'), getJson('/api/persona/versions')]);
				const ta = h('textarea', { class: 'full-box' }, cur.body || '');
				const reasonIn = h('input', { type: 'text', placeholder: '本次修订说明', value: 'Owner 手动更新' });
				box.replaceChildren(
					h('div', { class: 'card' },
						h('h3', null, `当前生效人格（v${cur.current_version} · 编辑者：${cur.editor_kind || '-'}）`),
						ta,
						state.me.role === 'owner' ? h('div', { class: 'form-row' }, reasonIn, h('button', { class: 'btn primary small', onClick: async () => { await putJson('/api/persona', { body: ta.value, reason: reasonIn.value || '更新' }); toast('已保存新版本'); loadObservatory(); } }, '保存新版本')) : null
					),
					h('div', { class: 'card' }, h('h3', null, '版本演化时间轴'),
						...(vers.items || []).map(v => h('div', { class: 'item-row' },
							h('div', null, h('strong', null, `v${v.version} (${v.editor_kind})`), ' · ', h('span', { class: 'muted' }, `${v.reason} · ${fmtTime(v.created_at)}`)),
							h('div', { class: 'header-actions' },
								h('button', { class: 'btn small', onClick: () => showModal(`人格 v${v.version}`, v.body) }, '查看全文'),
								state.me.role === 'owner' ? h('button', { class: 'btn small', onClick: async () => { await postJson('/api/persona/rollback', { target_version: v.version, reason: `回滚至 v${v.version}` }); toast(`已回滚至 v${v.version}`); loadObservatory(); } }, '回滚到此版') : null
							)
						)))
				);
			} else if (state.obsTab === 'initiative') {
				const [pois, evs, rems] = await Promise.all([getJson('/api/initiative/poi'), getJson('/api/initiative/events?limit=30'), getJson('/api/reminders')]);
				const titleIn = h('input', { type: 'text', placeholder: '新兴趣标题' });
				const descIn = h('input', { type: 'text', placeholder: '补充说明' });
				box.replaceChildren(
					h('div', { class: 'card' },
						h('div', { class: 'item-row' },
							h('h3', null, `POI 兴趣点（${(pois.items || []).length}）`),
							state.me.role === 'owner' ? h('button', { class: 'btn primary small', onClick: async () => { try { await postJson('/api/initiative/trigger-now', {}); toast('已给澪一次自主思考机会'); loadObservatory(); } catch (e) { toast(e.message); } } }, '立即触发自主思考') : null
						),
						h('div', { class: 'form-row' }, titleIn, descIn, h('button', { class: 'btn small', onClick: async () => { if (!titleIn.value.trim()) return; await postJson('/api/initiative/poi', { title: titleIn.value.trim(), description: descIn.value.trim() }); loadObservatory(); } }, '新增 POI')),
						...(pois.items || []).map(p => h('div', { class: 'item-row' },
							h('div', null, h('strong', null, p.title), ' ', h('span', { class: 'badge' }, p.status), h('div', { class: 'muted' }, p.description || p.notes || '')),
							h('button', { class: 'btn danger small', onClick: async () => { await delReq(`/api/initiative/poi/${p.poi_id}`); loadObservatory(); } }, '删除')
						))
					),
					h('div', { class: 'card' }, h('h3', null, '自主活动时间线'),
						...(evs.items || []).map(e => h('div', { class: 'item-row' },
							h('div', null, h('strong', null, `${e.trigger_kind} → ${e.action_taken}`), h('div', { class: 'muted' }, `${e.decision_summary || e.skip_reason || ''} · ${fmtTime(e.triggered_at)}`)),
							e.trace_id ? h('button', { class: 'btn small', onClick: () => openTrace(e.trace_id) }, '透视') : null
						))),
					h('div', { class: 'card' }, h('h3', null, `提醒与再唤醒（${(rems.items || []).length}）`),
						...(rems.items || []).map(r => h('div', { class: 'item-row' },
							h('div', null, h('strong', null, r.topic), ' ', h('span', { class: 'badge' }, `${r.purpose} · ${r.status}`), h('div', { class: 'muted' }, `计划时间：${fmtTime(r.due_at)}`)),
							r.status === 'pending' ? h('button', { class: 'btn danger small', onClick: async () => { await delReq(`/api/reminders/${r.reminder_id}`); loadObservatory(); } }, '取消') : null
						)))
				);
			}
		} catch (e) { box.replaceChildren(h('div', { class: 'error-text' }, e.message)); }
	}

	// ---- Status & Hot Config ----
	async function loadStatus() {
		const box = $('status-content');
		try {
			const st = await getJson('/api/status');
			const isAdmin = state.me.role === 'owner' || state.me.role === 'root';
			const cfg = isAdmin ? await getJson('/api/config') : null;
			const nodes = [
				h('div', { class: 'grid' },
					h('div', { class: 'stat-box' }, h('div', { class: 'muted' }, '宿主'), h('div', { class: 'stat-val' }, `${st.host.platform} · PID ${st.host.pid}`), h('div', { class: 'muted' }, `运行 ${st.host.uptime_sec}s · ${st.host.memory_mib} MiB`)),
					h('div', { class: 'stat-box' }, h('div', { class: 'muted' }, '模型内核'), h('div', { class: 'stat-val' }, `${st.engine.name}`), h('div', { class: 'muted' }, `${st.engine.ready ? '就绪' : '未就绪'} · 隔离域 ${st.engine.active_scopes}`)),
					h('div', { class: 'stat-box' }, h('div', { class: 'muted' }, '今日对话 / 自主'), h('div', { class: 'stat-val' }, `${st.usage_today.chat_calls} / ${st.usage_today.initiative_calls}`), h('div', { class: 'muted' }, `提醒 ${st.usage_today.reminder_calls} · 访客池 ${st.usage_today.guest_shared_used}/${st.usage_today.guest_shared_cap}`)),
					h('div', { class: 'stat-box' }, h('div', { class: 'muted' }, '今日记忆整理'), h('div', { class: 'stat-val' }, `${st.usage_today.memory_consolidation_calls} / ${st.usage_today.memory_consolidation_cap}`), h('div', { class: 'muted' }, `库 ${Math.round(st.storage.db_bytes / 1024)} KB`))
				),
				h('div', { class: 'card' }, h('h3', null, '独立通道插件（可随时关闭，不影响核心宿主）'),
					(st.channels || []).length === 0 ? h('div', { class: 'muted' }, '当前未挂载外部通道插件（纯本地 WebUI 模式运行正常）。') : null,
					...(st.channels || []).map(ch => h('div', { class: 'item-row' },
						h('div', null, h('strong', null, ch.display_name), ' ', h('span', { class: `badge ${ch.enabled ? 'ok' : 'bad'}` }, ch.state), h('div', { class: 'muted' }, ch.detail || '')),
						isAdmin ? h('div', { class: 'header-actions' },
							h('button', { class: 'btn small', onClick: async () => { await postJson(`/api/channels/${ch.channel_id}/toggle`, { enabled: !ch.enabled }); loadStatus(); } }, ch.enabled ? '停用' : '启用'),
							ch.enabled ? h('button', { class: 'btn small', onClick: async () => { await postJson(`/api/channels/${ch.channel_id}/reconnect`, {}); toast('已请求重连'); } }, '重连') : null
						) : null
					))
				)
			];
			if (cfg) {
				const cfgBox = h('textarea', { class: 'full-box' }, JSON.stringify(cfg, null, 2));
				nodes.push(h('div', { class: 'card' },
					h('h3', null, '热更新配置（保存立即生效，无需重启宿主）'),
					cfgBox,
					h('div', { class: 'form-row' }, h('button', { class: 'btn primary small', onClick: async () => { try { await patchJson('/api/config', JSON.parse(cfgBox.value)); toast('热配置已生效'); loadStatus(); } catch (e) { toast(e.message); } } }, '保存热配置'))
				));
			}
			box.replaceChildren(...nodes);
		} catch (e) { box.replaceChildren(h('div', { class: 'error-text' }, e.message)); }
	}

	// ---- Root Admin ----
	async function loadAdmin() {
		const box = $('admin-content');
		try {
			const ov = await getJson('/api/admin/overview');
			const uIn = h('input', { type: 'text', placeholder: '用户名' });
			const pIn = h('input', { type: 'password', placeholder: '密码（至少10位）' });
			const rSel = h('select', null, h('option', { value: 'trusted' }, 'trusted'), h('option', { value: 'guest' }, 'guest'), h('option', { value: 'owner' }, 'owner'));
			const dIn = h('input', { type: 'text', placeholder: '显示名' });
			box.replaceChildren(
				h('div', { class: 'card' }, h('h3', null, '新建账号'),
					h('div', { class: 'form-row' }, uIn, pIn, rSel, dIn, h('button', { class: 'btn primary small', onClick: async () => { try { await postJson('/api/admin/accounts', { username: uIn.value, password: pIn.value, role: rSel.value, display_name: dIn.value || uIn.value }); toast('账号已创建'); loadAdmin(); } catch (e) { toast(e.message); } } }, '创建'))),
				h('div', { class: 'card' }, h('h3', null, `已有账号（${(ov.accounts || []).length}）`),
					...(ov.accounts || []).map(a => h('div', { class: 'item-row' },
						h('div', null, h('strong', null, a.username), ' ', h('span', { class: 'badge' }, a.role), h('div', { class: 'muted' }, `person_id: ${a.person_id || 'null (系统独立)'}`))))),
				h('div', { class: 'card' }, h('h3', null, `多入口绑定（${(ov.bindings || []).length}）`),
					...(ov.bindings || []).map(b => h('div', { class: 'item-row' },
						h('div', null, h('strong', null, `${b.channel_type} · ${b.external_user_id}`), ' ', h('span', { class: `badge ${b.active ? 'ok' : 'bad'}` }, b.active ? '生效中' : '已撤销'), h('div', { class: 'muted' }, `person_id: ${b.person_id}`)),
						b.active ? h('button', { class: 'btn danger small', onClick: async () => { await delReq(`/api/admin/bindings/${b.binding_id}`); toast('已软撤销绑定（保留历史归属）'); loadAdmin(); } }, '撤销绑定') : null
					)))
			);
		} catch (e) { box.replaceChildren(h('div', { class: 'error-text' }, e.message)); }
	}

	// ---- Event Listeners ----
	$('login-form').addEventListener('submit', async ev => {
		ev.preventDefault();
		$('login-err').classList.add('hidden');
		try {
			await postJson('/api/auth/login', { username: $('login-user').value.trim(), password: $('login-pass').value });
			state.me = await getJson('/api/auth/me');
			enterApp();
		} catch (e) {
			$('login-err').textContent = e.message;
			$('login-err').classList.remove('hidden');
		}
	});

	$('logout-btn').addEventListener('click', async () => {
		try { await postJson('/api/auth/logout', {}); } catch {}
		state.me = null;
		showLogin();
	});

	$('chat-form').addEventListener('submit', sendMessage);
	$('chat-input').addEventListener('compositionstart', () => { state.composing = true; });
	$('chat-input').addEventListener('compositionend', () => { state.composing = false; });
	$('chat-input').addEventListener('keydown', ev => {
		if (ev.key === 'Enter' && !ev.shiftKey && !state.composing) {
			ev.preventDefault();
			$('chat-form').requestSubmit();
		}
	});
	$('file-input').addEventListener('change', ev => {
		for (const f of ev.target.files) {
			if (state.pendingFiles.length < 8) state.pendingFiles.push(f);
		}
		ev.target.value = '';
		renderFilePreviews();
	});
	$('load-older-btn').addEventListener('click', async () => {
		if (!state.activeConv || !state.nextCursor) return;
		const res = await getJson(`/api/conversations/${encodeURIComponent(state.activeConv.conversation_id)}/messages?before=${encodeURIComponent(state.nextCursor)}&limit=50`);
		state.messages = [...(res.items || []), ...state.messages];
		state.nextCursor = res.next_cursor;
		state.hasMore = Boolean(res.has_more);
		$('load-older-btn').classList.toggle('hidden', !state.hasMore);
		renderMessages(false);
	});

	$('aw-open-btn').addEventListener('click', async () => {
		const scope = $('aw-scope').value;
		if (scope === 'all_tools' && !confirm('确定要开启【全部工具自动批准】窗口吗？期间领地外高危操作也将自动放行。')) return;
		try {
			await postJson('/api/approvals/auto-window', { duration_minutes: Number($('aw-duration').value), scope, reason: $('aw-reason').value.trim() || '管理员开启' });
			toast('已开启限时自动批准窗口');
			loadApprovals();
		} catch (e) { toast(e.message); }
	});
	$('aw-revoke-btn').addEventListener('click', async () => {
		await delReq('/api/approvals/auto-window');
		toast('已撤销自动批准窗口');
		loadApprovals();
	});

	$('refresh-approvals').addEventListener('click', loadApprovals);
	$('refresh-status').addEventListener('click', loadStatus);
	$('refresh-admin').addEventListener('click', loadAdmin);
	$('restart-kernel-btn').addEventListener('click', async () => { try { await postJson('/api/control/restart-kernel', {}); toast('内核已重启'); } catch (e) { toast(e.message); } });
	$('restart-host-btn').addEventListener('click', async () => { if (!confirm('确定要重启宿主吗？')) return; try { await postJson('/api/control/restart-host', {}); toast('宿主正在优雅重启…'); } catch (e) { toast(e.message); } });
	$('modal-close').addEventListener('click', () => $('modal-backdrop').classList.add('hidden'));
	$('modal-backdrop').addEventListener('click', ev => { if (ev.target === $('modal-backdrop')) $('modal-backdrop').classList.add('hidden'); });
	document.querySelectorAll('.tab-btn').forEach(btn => btn.addEventListener('click', () => {
		state.obsTab = btn.dataset.obs;
		document.querySelectorAll('.tab-btn').forEach(b => b.classList.toggle('active', b === btn));
		loadObservatory();
	}));

	boot();
})();
