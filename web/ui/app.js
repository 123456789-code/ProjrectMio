/* global markdownit, katex, createChatMarkdown */
(() => {
  'use strict';

  const $ = (s, r = document) => r.querySelector(s);
  const $$ = (s, r = document) => [...r.querySelectorAll(s)];

  function h(tag, attrs, ...children) {
    const el = document.createElement(tag);
    if (attrs) {
      for (const [k, v] of Object.entries(attrs)) {
        if (v == null || v === false) continue;
        if (k === 'class') el.className = v;
        else if (k === 'style' && typeof v === 'string') el.setAttribute('style', v);
        else if (k.startsWith('on') && typeof v === 'function') el.addEventListener(k.slice(2), v);
        else if (k === 'dataset' && typeof v === 'object') Object.assign(el.dataset, v);
        else if (k in el && k !== 'list' && k !== 'type' && typeof v !== 'object') {
          try { el[k] = v; } catch { el.setAttribute(k, String(v)); }
        } else {
          el.setAttribute(k, v === true ? '' : String(v));
        }
      }
    }
    const append = c => {
      if (c == null || c === false || c === true) return;
      if (Array.isArray(c)) c.forEach(append);
      else el.append(c instanceof Node ? c : document.createTextNode(String(c)));
    };
    children.forEach(append);
    return el;
  }

  function icon(id) {
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    const use = document.createElementNS('http://www.w3.org/2000/svg', 'use');
    use.setAttribute('href', '#' + id);
    svg.appendChild(use);
    return svg;
  }

  function seg(el, onChange) {
    const btns = $$('button', el);
    const apiObj = {
      get value() {
        const cur = btns.find(b => b.getAttribute('aria-checked') === 'true');
        return cur ? cur.dataset.v : (btns[0]?.dataset.v || '');
      },
      set(val, silent = false) {
        btns.forEach(b => b.setAttribute('aria-checked', b.dataset.v === val ? 'true' : 'false'));
        if (!silent && onChange) onChange(apiObj.value);
      }
    };
    btns.forEach(b => b.addEventListener('click', () => {
      if (b.getAttribute('aria-checked') === 'true') return;
      apiObj.set(b.dataset.v);
    }));
    return apiObj;
  }

  function uuid() {
    if (crypto?.randomUUID) return crypto.randomUUID();
    return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, c => {
      const r = (Math.random() * 16) | 0;
      return (c === 'x' ? r : (r & 0x3) | 0x8).toString(16);
    });
  }

  function fmtBytes(n) {
    const v = Number(n || 0);
    if (v < 1024) return v + ' B';
    if (v < 1024 * 1024) return (v / 1024).toFixed(1) + ' KiB';
    if (v < 1024 * 1024 * 1024) return (v / 1024 / 1024).toFixed(1) + ' MiB';
    return (v / 1024 / 1024 / 1024).toFixed(2) + ' GiB';
  }

  function fmtDur(sec) {
    const s = Math.max(0, Math.floor(Number(sec || 0)));
    const d = Math.floor(s / 86400);
    const hh = Math.floor((s % 86400) / 3600);
    const mm = Math.floor((s % 3600) / 60);
    const ss = s % 60;
    if (d > 0) return `${d}天 ${hh}时 ${mm}分`;
    if (hh > 0) return `${hh}时 ${mm}分`;
    if (mm > 0) return `${mm}分 ${ss}秒`;
    return `${ss}秒`;
  }

  function parseDate(iso) {
    if (!iso) return null;
    const d = new Date(iso);
    return Number.isNaN(d.getTime()) ? null : d;
  }

  function fmtClock(iso) {
    const d = parseDate(iso);
    if (!d) return '';
    return d.toLocaleTimeString('zh-CN', { hour: '2-digit', minute: '2-digit', hour12: false });
  }

  function fmtDateTime(iso) {
    const d = parseDate(iso);
    if (!d) return '—';
    return d.toLocaleString('zh-CN', {
      month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false
    });
  }

  function fmtDayKey(iso) {
    const d = parseDate(iso);
    if (!d) return '';
    return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
  }

  function fmtDayLabel(iso) {
    const d = parseDate(iso);
    if (!d) return '';
    const today = fmtDayKey(new Date().toISOString());
    const yest = fmtDayKey(new Date(Date.now() - 86400000).toISOString());
    const key = fmtDayKey(iso);
    if (key === today) return '今天';
    if (key === yest) return '昨天';
    return d.toLocaleDateString('zh-CN', { year: 'numeric', month: 'long', day: 'numeric', weekday: 'short' });
  }

  function fmtCountdown(iso) {
    const d = parseDate(iso);
    if (!d) return '00:00';
    const sec = Math.max(0, Math.floor((d.getTime() - Date.now()) / 1000));
    const hh = Math.floor(sec / 3600);
    const mm = Math.floor((sec % 3600) / 60);
    const ss = sec % 60;
    const pad = n => String(n).padStart(2, '0');
    return hh > 0 ? `${pad(hh)}:${pad(mm)}:${pad(ss)}` : `${pad(mm)}:${pad(ss)}`;
  }

  function toast(text, kind = 'info') {
    const box = $('#toasts');
    const el = h('div', { class: `toast ${kind}` },
      icon(kind === 'ok' ? 'i-check' : kind === 'err' ? 'i-alert' : 'i-fish'),
      h('span', null, text)
    );
    box.append(el);
    setTimeout(() => {
      el.classList.add('out');
      setTimeout(() => el.remove(), 220);
    }, 3400);
  }

  function confirmBox(title, text, danger = false) {
    const dlg = $('#confirm');
    $('#confirmTitle').textContent = title;
    $('#confirmText').textContent = text;
    const ok = $('#confirmOk');
    ok.className = danger ? 'btn danger' : 'btn primary';
    return new Promise(resolve => {
      const onClose = () => {
        dlg.removeEventListener('close', onClose);
        resolve(dlg.returnValue === 'ok');
      };
      dlg.addEventListener('close', onClose);
      dlg.showModal();
    });
  }

  function openDetail(title, contentNode) {
    $('#detailTitle').textContent = title;
    const body = $('#detailBody');
    body.replaceChildren(contentNode);
    $('#detailDialog').showModal();
  }

  function openLightbox(url) {
    const dlg = $('#lightbox');
    $('img', dlg).src = url;
    dlg.showModal();
  }

  async function busy(btn, fn) {
    if (!btn || btn.disabled) return;
    btn.disabled = true;
    try {
      return await fn();
    } catch (err) {
      toast(err.message || '操作失败', 'err');
    } finally {
      btn.disabled = false;
    }
  }

  const md = (typeof createChatMarkdown === 'function' && typeof markdownit === 'function' && typeof katex === 'object')
    ? createChatMarkdown(markdownit, katex)
    : null;

  function renderMarkdownInto(el, text) {
    if (!text) {
      el.textContent = '';
      return;
    }
    if (!md) {
      el.textContent = text;
      return;
    }
    // markdown.js 强制 html:false 且 katex trust:false，无原始 HTML 注入路径
    el.innerHTML = md.render(text);
  }

  async function api(path, opts = {}) {
    const init = {
      method: opts.method || 'GET',
      credentials: 'same-origin',
      headers: { ...(opts.headers || {}) }
    };
    if (opts.body !== undefined) {
      if (opts.body instanceof FormData) {
        init.body = opts.body;
      } else {
        init.headers['Content-Type'] = 'application/json';
        init.body = JSON.stringify(opts.body);
      }
    }
    const res = await fetch(path, init);
    if (res.status === 204) return null;
    const ct = res.headers.get('content-type') || '';
    const data = ct.includes('application/json') ? await res.json().catch(() => null) : null;
    if (!res.ok) {
      if (res.status === 401 && !opts.allow401) {
        handleSessionExpired();
      }
      const msg = data?.error?.message || data?.message || `请求失败 (${res.status})`;
      const err = new Error(msg);
      err.status = res.status;
      err.code = data?.error?.code;
      err.data = data;
      throw err;
    }
    return data;
  }

  // ---------- 全局状态 ----------
  const S = {
    me: null,
    view: '',
    obsTab: 'traces',
    conversations: [],
    convId: null,
    messages: [],
    nextCursor: null,
    hasMore: false,
    loadingMore: false,
    mioState: { state: 'idle', detail: '' },
    streamText: '',
    streamTraceId: null,
    files: [],
    pendingClientMsgId: null,
    unreadApprovals: 0,
    pendingApprovalBanner: null,
    activeAutoWindow: null,
    ws: null,
    wsRetry: 0,
    wsTimer: null,
    pingTimer: null,
    awTimer: null,
    composing: false,
    obsMemoryIncludeDisabled: false,
    obsMemoryQuery: '',
    obsMemoryScope: 'scope:owner',
    obsAuditActor: ''
  };

  const ROLE_LABEL = {
    root: 'Root · 最高全权',
    owner: 'Owner · 主陪伴者',
    trusted: 'Trusted · 信任伙伴',
    guest: 'Guest · 访客'
  };

  const SOURCE_LABEL = {
    web: 'Web',
    qq: 'QQ',
    telegram: 'TG',
    initiative: '自主',
    reminder: '提醒',
    system: '系统'
  };

  const MIO_STATE_LABEL = {
    idle: '在线 · 随时可聊',
    thinking: '澪正在思考…',
    tool_running: '澪正在翻看或操作工具…',
    waiting_approval: '等待管理员在 WebUI 审批权限…',
    offline: '模型内核离线'
  };

  const KIND_LABEL = {
    owner_unified: '统一主线流',
    direct: '私聊',
    group: '群聊归档'
  };

  const TIER_LABEL = {
    vivid: '清晰 vivid',
    hazy: '模糊 hazy',
    faint: '微弱 faint',
    faded: '已淡忘 faded'
  };

  function isAdmin() {
    return S.me?.role === 'owner' || S.me?.role === 'root';
  }

  function canEditPersona() {
    return S.me?.role === 'owner' || S.me?.role === 'root';
  }

  function canManageAdmin() {
    return S.me?.role === 'root';
  }

  function allowedViews() {
    const role = S.me?.role;
    if (role === 'root') return ['chat', 'observatory', 'approvals', 'system', 'admin'];
    if (role === 'owner') return ['chat', 'observatory', 'approvals', 'system'];
    if (role === 'trusted') return ['chat', 'system'];
    return ['chat'];
  }

  function handleSessionExpired() {
    if (!S.me) return;
    S.me = null;
    closeWs();
    stopAwTimer();
    $('#app').hidden = true;
    $('#approvalToast').hidden = true;
    $('#login').hidden = false;
    $('#loginError').textContent = '登录状态已失效，请重新登录。';
  }

  // ---------- 导航与视图切换 ----------
  const NAV_META = {
    chat: { label: '对话', icon: 'i-chat' },
    observatory: { label: '透明观测台', icon: 'i-eye' },
    approvals: { label: '权限审批', icon: 'i-shield' },
    system: { label: '运行与配置', icon: 'i-gear' },
    admin: { label: '账号管理', icon: 'i-users' }
  };

  function renderNav() {
    const nav = $('#nav');
    nav.replaceChildren();
    for (const key of allowedViews()) {
      const m = NAV_META[key];
      const badge = key === 'approvals' ? h('span', { class: 'badge', id: 'navAprBadge', hidden: S.unreadApprovals <= 0 }, String(S.unreadApprovals)) : null;
      const btn = h('button', {
        type: 'button',
        dataset: { nav: key },
        'aria-current': S.view === key ? 'page' : null,
        onclick: () => switchView(key)
      }, icon(m.icon), h('span', null, m.label), badge);
      nav.append(btn);
    }
    updateApprovalBadge();
  }

  function updateApprovalBadge() {
    const b = $('#navAprBadge');
    if (!b) return;
    if (S.unreadApprovals > 0) {
      b.hidden = false;
      b.textContent = String(S.unreadApprovals);
    } else if (S.activeAutoWindow) {
      b.hidden = false;
      b.textContent = '自动';
    } else {
      b.hidden = true;
    }
  }

  function switchView(name, pushHash = true) {
    const allowed = allowedViews();
    if (!allowed.includes(name)) name = allowed[0];
    S.view = name;
    if (pushHash && location.hash !== '#' + name) {
      history.replaceState(null, '', '#' + name);
    }
    $$('#nav button').forEach(b => {
      if (b.dataset.nav === name) b.setAttribute('aria-current', 'page');
      else b.removeAttribute('aria-current');
    });
    $$('.view').forEach(v => { v.hidden = v.dataset.view !== name; });
    $('#convDock').hidden = !(name === 'chat' && S.conversations.length > 1);

    if (name === 'chat') {
      scrollThread(false);
    } else if (name === 'observatory') {
      loadObservatory();
    } else if (name === 'approvals') {
      loadApprovals();
    } else if (name === 'system') {
      loadSystem();
    } else if (name === 'admin') {
      loadAdmin();
    }
  }

  // ---------- 全局审批浮窗 ----------
  function renderApprovalToast(apr) {
    const box = $('#approvalToast');
    if (!apr || !isAdmin()) {
      box.hidden = true;
      box.replaceChildren();
      S.pendingApprovalBanner = null;
      return;
    }
    S.pendingApprovalBanner = apr;
    box.replaceChildren(
      h('div', { class: 'head' },
        h('b', null, icon('i-shield'), '澪请求权限审批'),
        h('button', {
          type: 'button',
          class: 'icon-btn',
          title: '收起',
          onclick: () => { box.hidden = true; }
        }, icon('i-x'))
      ),
      h('div', { class: 'tool' }, `${apr.tool_name} · ${apr.scope_summary || '需要管理员确认'}`),
      h('p', { class: 'reason' }, apr.reason || '未填写理由'),
      h('div', { class: 'acts' },
        h('button', {
          type: 'button',
          class: 'btn ghost sm',
          onclick: () => { box.hidden = true; switchView('approvals'); }
        }, '去审批中心'),
        h('button', {
          type: 'button',
          class: 'btn danger sm',
          onclick: e => busy(e.currentTarget, () => resolveApproval(apr.approval_id, 'deny'))
        }, '拒绝'),
        h('button', {
          type: 'button',
          class: 'btn primary sm',
          onclick: e => busy(e.currentTarget, () => resolveApproval(apr.approval_id, 'approve'))
        }, '批准执行')
      )
    );
    box.hidden = false;
  }

  async function resolveApproval(id, decision) {
    await api(`/api/approvals/${encodeURIComponent(id)}/resolve`, {
      method: 'POST',
      body: { decision }
    });
    toast(decision === 'approve' ? '已批准该操作' : '已拒绝该操作', decision === 'approve' ? 'ok' : 'info');
    if (S.pendingApprovalBanner?.approval_id === id) {
      renderApprovalToast(null);
    }
    S.unreadApprovals = Math.max(0, S.unreadApprovals - 1);
    updateApprovalBadge();
    if (S.view === 'approvals') await loadApprovals();
  }

  // ---------- WebSocket 实时事件流 ----------
  function connectWs() {
    closeWs();
    if (!S.me) return;
    const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
    const ws = new WebSocket(`${proto}//${location.host}/api/ws`);
    S.ws = ws;

    ws.addEventListener('open', () => {
      S.wsRetry = 0;
      updateChatPresence();
      S.pingTimer = setInterval(() => {
        if (ws.readyState === WebSocket.OPEN) {
          ws.send(JSON.stringify({ type: 'ping' }));
        }
      }, 25000);
    });

    ws.addEventListener('message', ev => {
      let env;
      try { env = JSON.parse(ev.data); } catch { return; }
      handleWsEvent(env.event, env.data);
    });

    ws.addEventListener('close', () => {
      if (S.pingTimer) { clearInterval(S.pingTimer); S.pingTimer = null; }
      if (!S.me) return;
      updateChatPresence(true);
      const delay = Math.min(15000, 1000 * Math.pow(1.7, S.wsRetry++));
      S.wsTimer = setTimeout(connectWs, delay);
    });
  }

  function closeWs() {
    if (S.wsTimer) { clearTimeout(S.wsTimer); S.wsTimer = null; }
    if (S.pingTimer) { clearInterval(S.pingTimer); S.pingTimer = null; }
    if (S.ws) {
      const old = S.ws;
      S.ws = null;
      try { old.close(); } catch {}
    }
  }

  function handleWsEvent(event, data) {
    if (!event) return;
    if (event === 'hello') {
      if (typeof data?.unread_approvals === 'number') {
        S.unreadApprovals = data.unread_approvals;
        updateApprovalBadge();
      }
      return;
    }
    if (event === 'pong') return;

    if (event === 'mio.status') {
      if (!data?.conversation_id || data.conversation_id === S.convId) {
        S.mioState = { state: data.state || 'idle', detail: data.detail || '' };
        if (data.state === 'idle') {
          S.streamText = '';
          S.streamTraceId = null;
        }
        updateChatPresence();
        renderStreamBubble();
      }
      return;
    }

    if (event === 'mio.stream_chunk') {
      if (data?.kind && data.kind !== 'text') return;
      if (data?.conversation_id === S.convId) {
        if (data.trace_id && data.trace_id !== S.streamTraceId) {
          S.streamTraceId = data.trace_id;
          S.streamText = '';
        }
        if (data.chunk) S.streamText += data.chunk;
        if (data.done) {
          S.streamText = '';
          S.streamTraceId = null;
        }
        renderStreamBubble();
      }
      return;
    }

    if (event === 'message.created') {
      const msg = data?.message;
      const cid = data?.conversation_id || msg?.conversation_id;
      if (!msg) return;
      const conv = S.conversations.find(c => c.conversation_id === cid);
      if (conv) {
        conv.last_message_preview = msg.content_text || (msg.attachments?.length ? '[附件]' : '');
        conv.last_message_at = msg.created_at;
        renderConvList();
      }
      if (cid === S.convId) {
        if (msg.sender_kind === 'mio') {
          S.streamText = '';
          S.streamTraceId = null;
        }
        upsertMessage(msg);
      }
      return;
    }

    if (event === 'message.updated' || event === 'delivery.updated') {
      const mid = data?.message_id;
      if (!mid) return;
      const msg = S.messages.find(m => m.message_id === mid);
      if (msg) {
        if (data.status && event === 'message.updated') msg.status = data.status;
        if (Array.isArray(data.deliveries)) {
          msg.deliveries = data.deliveries;
        } else if (event === 'delivery.updated' && data.delivery_id) {
          msg.deliveries = msg.deliveries || [];
          const idx = msg.deliveries.findIndex(d => d.delivery_id === data.delivery_id);
          if (idx >= 0) msg.deliveries[idx] = { ...msg.deliveries[idx], ...data };
          else msg.deliveries.push(data);
        }
        renderThread(false);
      }
      if (S.view === 'system') loadSystem();
      return;
    }

    if (event === 'approval.requested') {
      S.unreadApprovals += 1;
      updateApprovalBadge();
      renderApprovalToast(data);
      if (S.view === 'approvals') loadApprovals();
      return;
    }

    if (event === 'approval.resolved') {
      S.unreadApprovals = Math.max(0, S.unreadApprovals - 1);
      updateApprovalBadge();
      if (S.pendingApprovalBanner?.approval_id === data?.approval_id) {
        renderApprovalToast(null);
      }
      if (S.view === 'approvals') loadApprovals();
      return;
    }

    if (event === 'auto_approval.updated') {
      S.activeAutoWindow = data?.active_window || null;
      updateApprovalBadge();
      updateAutoWindowUi();
      return;
    }

    if (event === 'channel.status' && S.view === 'system') {
      loadSystem();
      return;
    }

    if (event === 'initiative.event') {
      if (S.view === 'observatory' && S.obsTab === 'initiative') loadObsInitiative();
    }
  }

  // ---------- 对话视图 ----------
  async function loadConversations() {
    if (!allowedViews().includes('chat')) {
      S.conversations = [];
      return;
    }
    const res = await api('/api/conversations');
    S.conversations = res?.items || [];
    renderConvList();
    if (!S.convId || !S.conversations.some(c => c.conversation_id === S.convId)) {
      S.convId = S.conversations[0]?.conversation_id || null;
    }
    $('#convDock').hidden = !(S.view === 'chat' && S.conversations.length > 1);
    if (S.convId) await selectConversation(S.convId);
    else renderThread(false);
  }

  function renderConvList() {
    const list = $('#convList');
    list.replaceChildren();
    for (const c of S.conversations) {
      const btn = h('button', {
        type: 'button',
        class: `conv-item${c.conversation_id === S.convId ? ' active' : ''}`,
        onclick: () => selectConversation(c.conversation_id)
      },
        h('b', null, c.title || c.conversation_id),
        h('small', null, c.last_message_preview || KIND_LABEL[c.kind] || c.kind)
      );
      list.append(btn);
    }
  }

  async function selectConversation(id) {
    S.convId = id;
    S.messages = [];
    S.nextCursor = null;
    S.hasMore = false;
    S.streamText = '';
    S.streamTraceId = null;
    S.pendingClientMsgId = null;

    const conv = S.conversations.find(c => c.conversation_id === id);
    $('#chatName').textContent = conv?.title || '御坂澪';
    $('#chatKind').textContent = KIND_LABEL[conv?.kind] || (conv?.kind || '');
    S.mioState = { state: conv?.mio_state || 'idle', detail: '' };
    updateChatPresence();
    renderConvList();

    const canSend = conv ? conv.can_send !== false : true;
    $('#composer').hidden = !canSend;

    try {
      const res = await api(`/api/conversations/${encodeURIComponent(id)}/messages?limit=50`);
      S.messages = res?.items || [];
      S.nextCursor = res?.next_cursor || null;
      S.hasMore = !!res?.has_more;
      renderThread(true);
    } catch (err) {
      toast(err.message || '读取消息失败', 'err');
    }
  }

  async function loadOlderMessages() {
    if (!S.convId || !S.hasMore || !S.nextCursor || S.loadingMore) return;
    S.loadingMore = true;
    const thread = $('#thread');
    const prevHeight = thread.scrollHeight;
    const prevTop = thread.scrollTop;
    try {
      const res = await api(`/api/conversations/${encodeURIComponent(S.convId)}/messages?limit=50&before=${encodeURIComponent(S.nextCursor)}`);
      const older = res?.items || [];
      const seen = new Set(S.messages.map(m => m.message_id));
      const merged = [...older.filter(m => !seen.has(m.message_id)), ...S.messages];
      S.messages = merged;
      S.nextCursor = res?.next_cursor || null;
      S.hasMore = !!res?.has_more;
      renderThread(false);
      thread.scrollTop = thread.scrollHeight - prevHeight + prevTop;
    } catch (err) {
      toast(err.message || '加载更早消息失败', 'err');
    } finally {
      S.loadingMore = false;
    }
  }

  function upsertMessage(msg) {
    const idx = S.messages.findIndex(m =>
      m.message_id === msg.message_id ||
      (msg.client_msg_id && m.client_msg_id === msg.client_msg_id)
    );
    const nearBottom = isNearBottom();
    if (idx >= 0) {
      S.messages[idx] = { ...S.messages[idx], ...msg };
    } else {
      S.messages.push(msg);
      S.messages.sort((a, b) => String(a.created_at || '').localeCompare(String(b.created_at || '')));
    }
    renderThread(nearBottom);
  }

  function updateChatPresence(disconnected = false) {
    const dot = $('#presence');
    const label = $('#chatState');
    if (disconnected) {
      dot.className = 'presence';
      label.textContent = '实时通道重连中…';
      return;
    }
    const st = S.mioState.state || 'idle';
    if (st === 'offline') dot.className = 'presence';
    else if (st === 'idle') dot.className = 'presence on';
    else dot.className = 'presence busy';
    label.textContent = S.mioState.detail || MIO_STATE_LABEL[st] || st;
  }

  function isNearBottom() {
    const t = $('#thread');
    return t.scrollHeight - t.scrollTop - t.clientHeight < 110;
  }

  function scrollThread(force = true) {
    const t = $('#thread');
    if (force || isNearBottom()) {
      requestAnimationFrame(() => {
        t.scrollTop = t.scrollHeight;
        $('#toBottom').hidden = true;
      });
    }
  }

  function renderThread(scrollToEnd = false) {
    const thread = $('#thread');
    thread.replaceChildren();

    if (S.hasMore) {
      thread.append(h('div', { class: 'more-bar' },
        h('button', {
          type: 'button',
          class: 'btn ghost sm',
          onclick: loadOlderMessages
        }, '加载更早记录')
      ));
    }

    if (S.messages.length === 0 && !S.streamText && S.mioState.state === 'idle') {
      const prompts = [
        '澪，今天过得怎么样？',
        '帮我看看 D:\\Fish 里最近有什么新东西',
        '你现在记得关于我的哪些事？'
      ];
      thread.append(h('div', { class: 'empty' },
        h('img', { src: '/assets/mio-avatar.jpg', alt: '御坂澪' }),
        h('h2', null, '御坂澪正在这里等你'),
        h('p', null, '「我想多认识一点这个世界。也想做出一些属于我的东西。」'),
        h('div', { class: 'prompts' },
          prompts.map(p => h('button', {
            type: 'button',
            onclick: () => {
              const inp = $('#input');
              inp.value = p;
              syncInputUi();
              inp.focus();
            }
          }, p))
        )
      ));
      return;
    }

    let prevDay = '';
    const msgs = S.messages;
    for (let i = 0; i < msgs.length; i++) {
      const m = msgs[i];
      const day = fmtDayKey(m.created_at);
      if (day && day !== prevDay) {
        prevDay = day;
        thread.append(h('div', { class: 'day' },
          h('span', null, icon('i-fish'), fmtDayLabel(m.created_at))
        ));
      }

      const prev = msgs[i - 1];
      const next = msgs[i + 1];
      const mine = m.sender_kind === 'person' && m.sender_person_id === S.me?.person_id;
      const isMio = m.sender_kind === 'mio';
      const sameKey = x => x && fmtDayKey(x.created_at) === day && x.sender_kind === m.sender_kind && x.sender_person_id === m.sender_person_id;
      const first = !sameKey(prev);
      const last = !sameKey(next);

      const cls = ['msg', mine ? 'me' : 'mio'];
      if (first) cls.push('first');
      if (last) cls.push('last');
      if (m._localState === 'sending') cls.push('sending');
      if (m._localState === 'failed') cls.push('failed');

      const bubble = h('div', { class: 'bubble' });
      if (!mine && !isMio && first && m.sender_display_name) {
        bubble.append(h('div', { class: 'sender-name' }, m.sender_display_name));
      }

      if (m.content_text) {
        const textNode = h('div', { class: 'text' });
        renderMarkdownInto(textNode, m.content_text);
        bubble.append(textNode);
      }

      const atts = m.attachments || [];
      const imgs = atts.filter(a => a.kind === 'image');
      const others = atts.filter(a => a.kind !== 'image');

      if (imgs.length) {
        const grid = h('div', { class: `imgs${imgs.length === 1 ? ' one' : ''}` });
        for (const a of imgs) {
          if (a.blob_available === false) {
            grid.append(h('div', { class: 'file' }, icon('i-file'), h('span', null, `${a.original_name || '图片'}（原件已清理）`)));
          } else {
            grid.append(h('img', {
              src: a.url,
              alt: a.original_name || '图片',
              loading: 'lazy',
              onclick: () => openLightbox(a.url)
            }));
          }
        }
        bubble.append(grid);
      }

      for (const a of others) {
        if (a.blob_available === false) {
          bubble.append(h('div', { class: 'file' },
            icon('i-file'),
            h('span', null, `${a.original_name || '文件'}（原件已清理）`)
          ));
        } else {
          bubble.append(h('a', { class: 'file', href: a.url, download: a.original_name || '' },
            icon('i-file'),
            h('span', null, a.original_name || '附件'),
            h('small', null, fmtBytes(a.size_bytes))
          ));
        }
      }

      const meta = h('div', { class: 'meta' });
      const srcTag = SOURCE_LABEL[m.source_channel];
      if (srcTag && m.source_channel !== 'web') {
        meta.append(h('span', { class: 'tag mute' }, srcTag));
      }
      if (m.created_at) meta.append(h('span', null, fmtClock(m.created_at)));
      if (m._localState === 'sending') meta.append(h('span', null, '发送中…'));
      if (m._localState === 'failed') {
        meta.append(h('span', { class: 'err' }, m._error || '发送失败'));
        meta.append(h('button', {
          type: 'button',
          class: 'retry',
          onclick: () => retryLocalMessage(m)
        }, '重试'));
      }
      if (Array.isArray(m.deliveries) && m.deliveries.length) {
        for (const d of m.deliveries) {
          const ok = d.status === 'accepted' || d.status === 'delivered';
          const bad = d.status === 'failed';
          meta.append(h('span', {
            class: `tag ${ok ? 'ok' : bad ? 'err' : 'warn'}`,
            title: d.error_message || d.meaning || d.status
          }, `${(d.channel_type || '').toUpperCase()} ${ok ? '已投递' : bad ? '失败' : d.status}`));
        }
      }
      if (isAdmin() && m.trace_id) {
        meta.append(h('button', {
          type: 'button',
          class: 'trace-link',
          onclick: () => inspectTrace(m.trace_id)
        }, icon('i-eye'), '透视'));
      }

      const col = h('div', { class: 'col' }, bubble, meta);
      const row = h('div', { class: cls.join(' ') },
        mine ? null : h('img', { class: 'avatar', src: '/assets/mio-avatar.jpg', alt: '' }),
        col
      );
      thread.append(row);
    }

    renderStreamBubble(thread);
    if (scrollToEnd) scrollThread(true);
  }

  function renderStreamBubble(targetThread = $('#thread')) {
    const existing = $('.msg.stream', targetThread);
    const active = S.streamText || (S.mioState.state && S.mioState.state !== 'idle' && S.mioState.state !== 'offline');
    if (!active) {
      if (existing) existing.remove();
      return;
    }
    const near = isNearBottom();
    const bubble = h('div', { class: 'bubble' });
    if (S.streamText) {
      const t = h('div', { class: 'text' });
      renderMarkdownInto(t, S.streamText);
      bubble.append(t);
    } else {
      bubble.append(h('div', { class: 'typing' }, h('i'), h('i'), h('i')));
    }
    const statusText = S.mioState.detail || MIO_STATE_LABEL[S.mioState.state] || '思考中…';
    const node = h('div', { class: 'msg mio first last stream' },
      h('img', { class: 'avatar', src: '/assets/mio-avatar.jpg', alt: '' }),
      h('div', { class: 'col' },
        bubble,
        h('div', { class: 'meta' }, h('span', null, statusText))
      )
    );
    if (existing) existing.replaceWith(node);
    else targetThread.append(node);
    if (near) scrollThread(true);
  }

  // ---------- 附件与发送 ----------
  function addFiles(fileList) {
    const incoming = [...fileList];
    const next = [...S.files];
    for (const f of incoming) {
      if (next.length >= 8) {
        toast('单条消息最多附带 8 个文件', 'err');
        break;
      }
      const total = next.reduce((s, x) => s + x.size, 0) + f.size;
      if (total > 20 * 1024 * 1024) {
        toast('附件总大小不能超过 20 MiB', 'err');
        break;
      }
      next.push(f);
    }
    S.files = next;
    renderPreviews();
    syncInputUi();
  }

  function renderPreviews() {
    const box = $('#previews');
    box.replaceChildren();
    S.files.forEach((f, idx) => {
      const isImg = (f.type || '').startsWith('image/');
      const chip = h('div', { class: 'preview' });
      if (isImg) {
        const url = URL.createObjectURL(f);
        const img = h('img', { src: url, alt: f.name, onload: () => URL.revokeObjectURL(url) });
        chip.append(img);
      } else {
        chip.append(icon('i-file'));
      }
      chip.append(
        h('span', { title: f.name }, f.name),
        h('button', {
          type: 'button',
          'aria-label': '移除',
          onclick: () => {
            S.files.splice(idx, 1);
            renderPreviews();
            syncInputUi();
          }
        }, icon('i-x'))
      );
      box.append(chip);
    });
  }

  function syncInputUi() {
    const inp = $('#input');
    inp.style.height = 'auto';
    inp.style.height = Math.min(180, Math.max(24, inp.scrollHeight)) + 'px';
    const len = inp.value.length;
    $('#counter').textContent = len > 1500 ? `${len} / 20000` : '';
    $('#send').disabled = !S.convId || (!inp.value.trim() && S.files.length === 0);
  }

  async function sendChatMessage() {
    if (!S.convId) return;
    const inp = $('#input');
    const text = inp.value.trim();
    const files = [...S.files];
    if (!text && files.length === 0) return;

    const clientId = S.pendingClientMsgId || uuid();
    S.pendingClientMsgId = null;

    const optimistic = {
      message_id: 'local:' + clientId,
      conversation_id: S.convId,
      client_msg_id: clientId,
      sender_kind: 'person',
      sender_person_id: S.me?.person_id,
      sender_display_name: S.me?.display_name || S.me?.username,
      source_channel: 'web',
      content_text: text,
      attachments: [],
      created_at: new Date().toISOString(),
      _localState: 'sending',
      _files: files
    };

    inp.value = '';
    S.files = [];
    renderPreviews();
    syncInputUi();
    upsertMessage(optimistic);

    await transmitMessage(optimistic);
  }

  async function retryLocalMessage(localMsg) {
    localMsg._localState = 'sending';
    localMsg._error = null;
    renderThread(false);
    await transmitMessage(localMsg);
  }

  async function transmitMessage(localMsg) {
    try {
      let body;
      if (localMsg._files && localMsg._files.length > 0) {
        const fd = new FormData();
        fd.append('client_msg_id', localMsg.client_msg_id);
        if (localMsg.content_text) fd.append('text', localMsg.content_text);
        for (const f of localMsg._files) fd.append('files', f, f.name);
        body = fd;
      } else {
        body = {
          client_msg_id: localMsg.client_msg_id,
          text: localMsg.content_text
        };
      }
      const res = await api(`/api/conversations/${encodeURIComponent(localMsg.conversation_id)}/messages`, {
        method: 'POST',
        body
      });
      if (res?.message) {
        delete localMsg._localState;
        delete localMsg._files;
        delete localMsg._error;
        upsertMessage(res.message);
      }
    } catch (err) {
      localMsg._localState = 'failed';
      localMsg._error = err.message || '发送失败';
      renderThread(false);
      toast(localMsg._error, 'err');
    }
  }

  // ---------- 透明观测台 ----------
  async function loadObservatory() {
    if (S.obsTab === 'traces') await loadObsTraces();
    else if (S.obsTab === 'memory') await loadObsMemory();
    else if (S.obsTab === 'persona') await loadObsPersona();
    else if (S.obsTab === 'initiative') await loadObsInitiative();
    else if (S.obsTab === 'audit') await loadObsAudit();
  }

  async function loadObsTraces() {
    const body = $('#obsBody');
    body.replaceChildren(h('p', { class: 'empty-mini' }, '正在加载回合透视与工具目录…'));
    try {
      const [toolsRes, tracesRes] = await Promise.all([
        api('/api/tools'),
        api('/api/traces?limit=40')
      ]);
      const tools = toolsRes?.items || [];
      const traces = tracesRes?.items || [];

      const toolCard = h('article', { class: 'card' },
        h('div', { class: 'card-head' },
          h('h2', { class: 'pill' }, icon('i-plug'), `当前挂载的真实工具（${tools.length}）`),
          h('button', { type: 'button', class: 'btn ghost sm', onclick: loadObsTraces }, icon('i-refresh'), '刷新')
        ),
        tools.length
          ? h('div', { class: 'chips' }, tools.map(t =>
              h('button', {
                type: 'button',
                class: `chip${t.enabled === false ? ' warn' : ''}`,
                style: 'cursor:pointer',
                title: t.description || t.name,
                onclick: () => openDetail(`工具说明 · ${t.name}`, h('div', { class: 'form' },
                  h('p', { class: 'note' }, `${t.provider || 'mio'} · ${t.category || ''}`),
                  h('p', null, t.description || '无说明'),
                  t.input_schema ? h('pre', { class: 'json-pre' }, JSON.stringify(t.input_schema, null, 2)) : null
                ))
              }, t.name)
            ))
          : h('p', { class: 'empty-mini' }, '暂无工具')
      );

      const traceList = h('div', { class: 'list' });
      if (!traces.length) {
        traceList.append(h('p', { class: 'empty-mini' }, '还没有对话或自主回合记录。发送一条消息后这里会出现完整透明轨迹。'));
      } else {
        for (const tr of traces) {
          const ok = !tr.error_message;
          traceList.append(h('div', { class: 'row' },
            h('div', { class: 'row-main' },
              h('b', null, `${tr.trigger_kind || 'turn'} · ${tr.conversation_id || ''}`),
              h('small', null, `${fmtDateTime(tr.started_at)} · 引擎 ${tr.engine_name || '—'} · 记忆 ${tr.injected_memory_count ?? 0} 条 · 工具 ${tr.tool_call_count ?? 0} 次 · ${tr.stop_reason || '—'}`)
            ),
            h('div', { class: 'row-end' },
              h('span', { class: `tag ${ok ? 'ok' : 'err'}` }, ok ? '完成' : '异常'),
              h('button', {
                type: 'button',
                class: 'btn ghost sm',
                onclick: () => inspectTrace(tr.trace_id)
              }, icon('i-eye'), '透视')
            )
          ));
        }
      }

      const traceCard = h('article', { class: 'card' },
        h('h2', { class: 'pill' }, icon('i-eye'), '最近回合记录'),
        traceList
      );
      body.replaceChildren(toolCard, traceCard);
    } catch (err) {
      body.replaceChildren(h('p', { class: 'form-error' }, err.message || '加载失败'));
    }
  }

  async function inspectTrace(traceId) {
    try {
      const tr = await api(`/api/traces/${encodeURIComponent(traceId)}`);
      const wrap = h('div', { class: 'form' });

      wrap.append(h('div', { class: 'kv' },
        h('span', null, '回合 ID'), h('b', null, tr.trace_id),
        h('span', null, '会话 / 作用域'), h('b', null, `${tr.conversation_id || '—'} · ${tr.isolation_scope_id || '—'}`),
        h('span', null, '引擎 / 触发'), h('b', null, `${tr.engine_name || '—'} · ${tr.trigger_kind || '—'}`),
        h('span', null, '时间'), h('b', null, `${fmtDateTime(tr.started_at)} → ${fmtDateTime(tr.completed_at)}`),
        h('span', null, '结果'), h('b', null, tr.error_message ? `错误：${tr.error_message}` : (tr.stop_reason || '正常结束'))
      ));

      const mi = tr.model_input || {};
      if (mi.persona_version != null || mi.context_header) {
        wrap.append(
          h('h4', { style: 'margin:10px 0 4px;font-size:13px;color:var(--blue-deep)' }, `模型上下文输入（人格 v${mi.persona_version ?? '?'}）`),
          mi.context_header ? h('pre', { class: 'json-pre' }, mi.context_header) : null
        );
      }

      const mems = tr.injected_memories || [];
      wrap.append(h('h4', { style: 'margin:10px 0 4px;font-size:13px;color:var(--blue-deep)' }, `本轮注入记忆（${mems.length}）`));
      if (mems.length) {
        const ml = h('div', { class: 'list' });
        for (const m of mems) {
          const pct = m.clarity != null ? `${Math.round(Number(m.clarity) * 100)}%` : '';
          ml.append(h('div', { class: 'row' },
            h('div', { class: 'row-main' },
              h('b', null, `[${m.layer || 'L2'}] ${m.title || m.subject || m.id || ''}`),
              h('small', null, m.rendered_text || m.body || '')
            ),
            h('div', { class: 'row-end' },
              m.rendered_tier ? h('span', { class: 'tag' }, `${m.rendered_tier} ${pct}`) : null
            )
          ));
        }
        wrap.append(ml);
      } else {
        wrap.append(h('p', { class: 'note' }, '本轮未额外注入 L2/L3 记忆。'));
      }

      const calls = tr.tool_calls || [];
      wrap.append(h('h4', { style: 'margin:10px 0 4px;font-size:13px;color:var(--blue-deep)' }, `工具调用记录（${calls.length}）`));
      if (calls.length) {
        const cl = h('div', { class: 'list' });
        for (const c of calls) {
          cl.append(h('div', { class: 'row', style: 'flex-direction:column;align-items:stretch' },
            h('div', { class: 'card-head', style: 'margin-bottom:4px' },
              h('b', null, c.tool_name || c.name || 'tool'),
              c.duration_ms != null ? h('span', { class: 'tag mute' }, `${c.duration_ms} ms`) : null
            ),
            h('pre', { class: 'json-pre', style: 'max-height:140px' }, JSON.stringify({ arguments: c.arguments, result: c.result }, null, 2))
          ));
        }
        wrap.append(cl);
      } else {
        wrap.append(h('p', { class: 'note' }, '本轮未调用外部工具。'));
      }

      const rawDetails = h('details', null,
        h('summary', { style: 'cursor:pointer;font-size:12.5px;color:var(--ink-2);margin-top:8px' }, '展开完整原始 Trace JSON'),
        h('pre', { class: 'json-pre', style: 'margin-top:8px' }, JSON.stringify(tr, null, 2))
      );
      wrap.append(rawDetails);
      openDetail(`回合透视 · ${tr.trigger_kind || 'turn'}`, wrap);
    } catch (err) {
      toast(err.message || '读取回合详情失败', 'err');
    }
  }

  async function loadObsMemory() {
    const body = $('#obsBody');
    body.replaceChildren(h('p', { class: 'empty-mini' }, '正在加载情景记忆与事实…'));
    try {
      const qs = new URLSearchParams();
      if (S.obsMemoryScope) qs.set('scope', S.obsMemoryScope);
      if (S.obsMemoryIncludeDisabled) qs.set('include_disabled', 'true');
      if (S.obsMemoryQuery) qs.set('q', S.obsMemoryQuery);
      qs.set('limit', '60');

      const fqs = new URLSearchParams();
      if (S.obsMemoryScope) fqs.set('scope', S.obsMemoryScope);
      if (S.obsMemoryIncludeDisabled) fqs.set('include_inactive', 'true');

      const [epRes, factRes] = await Promise.all([
        api('/api/memory/episodes?' + qs.toString()),
        api('/api/memory/facts?' + fqs.toString())
      ]);
      const episodes = epRes?.items || [];
      const facts = factRes?.items || [];

      const qInput = h('input', {
        value: S.obsMemoryQuery,
        placeholder: '按标题或内容检索情景记忆…',
        onkeydown: e => { if (e.key === 'Enter') { S.obsMemoryQuery = qInput.value.trim(); loadObsMemory(); } }
      });

      const toolbar = h('article', { class: 'card' },
        h('div', { class: 'card-head' },
          h('h2', { class: 'pill' }, icon('i-spark'), '记忆控制与遗忘检索'),
          h('div', { class: 'row-end' },
            h('button', {
              type: 'button',
              class: 'btn ghost sm',
              onclick: e => busy(e.currentTarget, async () => {
                const r = await api('/api/memory/consolidate-now', { method: 'POST', body: { force: false } });
                toast(r?.triggered ? `整理完成：处理 ${r.processed_messages ?? 0} 条消息` : '当前暂无需要整理的新消息或已达今日上限', 'ok');
                await loadObsMemory();
              })
            }, '触发整理'),
            h('button', {
              type: 'button',
              class: 'btn primary sm',
              onclick: e => busy(e.currentTarget, async () => {
                const r = await api('/api/memory/consolidate-now', { method: 'POST', body: { force: true } });
                toast(`强制整理完成：处理 ${r?.processed_messages ?? 0} 条消息`, 'ok');
                await loadObsMemory();
              })
            }, '强制整理')
          )
        ),
        h('div', { class: 'grid-2' },
          h('label', { class: 'field' }, h('span', null, '关键词检索'), qInput),
          h('div', { class: 'form-actions', style: 'align-items:flex-end' },
            h('label', { style: 'display:inline-flex;align-items:center;gap:6px;font-size:13px;color:var(--ink-2);cursor:pointer;margin-right:auto' },
              h('input', {
                type: 'checkbox',
                checked: S.obsMemoryIncludeDisabled,
                onchange: e => { S.obsMemoryIncludeDisabled = e.target.checked; loadObsMemory(); }
              }),
              '显示已禁用/非活跃'
            ),
            h('button', {
              type: 'button',
              class: 'btn ghost sm',
              onclick: () => { S.obsMemoryQuery = qInput.value.trim(); loadObsMemory(); }
            }, '检索')
          )
        )
      );

      const epList = h('div', { class: 'list' });
      if (!episodes.length) {
        epList.append(h('p', { class: 'empty-mini' }, '当前条件下没有 L2 情景经历。对话沉淀后，异步记忆整理器会自动生成三层衰减记忆。'));
      } else {
        for (const ep of episodes) {
          const clarity = Math.round(Number(ep.current_clarity ?? 0) * 100);
          const tier = ep.current_tier || 'faded';
          const tierClass = tier === 'vivid' ? 'ok' : tier === 'hazy' ? '' : tier === 'faint' ? 'warn' : 'mute';
          const barClass = clarity >= 65 ? 'ok' : clarity >= 30 ? '' : 'warn';

          const tierBox = (key, label, text) => h('div', { class: `tier-box${tier === key ? ' active' : ''}` },
            h('small', null, label + (tier === key ? ' · 当前生效' : '')),
            h('div', null, text || '（空）')
          );

          epList.append(h('div', { class: 'row', style: 'flex-direction:column;align-items:stretch;gap:8px' },
            h('div', { class: 'card-head', style: 'margin-bottom:0' },
              h('div', { class: 'row-main' },
                h('b', null, ep.title || '未命名情景'),
                h('small', null, `发生于 ${fmtDateTime(ep.occurred_at)} · 半衰期 ${ep.half_life_days ?? '?'} 天 · 强化 ${ep.reinforce_count ?? 0} 次`)
              ),
              h('div', { class: 'row-end' },
                ep.pinned ? h('span', { class: 'tag ok' }, '已置顶') : null,
                ep.disabled ? h('span', { class: 'tag err' }, '已禁用') : null,
                h('span', { class: `tag ${tierClass}` }, `${TIER_LABEL[tier] || tier} · ${clarity}%`),
                h('button', {
                  type: 'button',
                  class: 'btn ghost sm',
                  onclick: e => busy(e.currentTarget, async () => {
                    await api(`/api/memory/episodes/${encodeURIComponent(ep.episode_id)}`, {
                      method: 'PATCH',
                      body: { pinned: !ep.pinned }
                    });
                    toast(ep.pinned ? '已取消置顶' : '已置顶防遗忘', 'ok');
                    await loadObsMemory();
                  })
                }, ep.pinned ? '取消置顶' : '置顶'),
                h('button', {
                  type: 'button',
                  class: `btn ${ep.disabled ? 'ghost' : 'danger'} sm`,
                  onclick: e => busy(e.currentTarget, async () => {
                    await api(`/api/memory/episodes/${encodeURIComponent(ep.episode_id)}`, {
                      method: 'PATCH',
                      body: { disabled: !ep.disabled }
                    });
                    toast(ep.disabled ? '已恢复该记忆' : '已禁用该记忆并刷新上下文', 'ok');
                    await loadObsMemory();
                  })
                }, ep.disabled ? '恢复' : '禁用')
              )
            ),
            h('div', { class: 'meter' }, h('div', { class: `bar ${barClass}`, style: `width:${clarity}%` })),
            h('div', { class: 'grid-3', style: 'display:grid;grid-template-columns:repeat(auto-fit,minmax(200px,1fr));gap:8px' },
              tierBox('vivid', '清晰层 (vivid)', ep.vivid_text),
              tierBox('hazy', '模糊层 (hazy)', ep.hazy_text),
              tierBox('faint', '微弱层 (faint)', ep.faint_text)
            )
          ));
        }
      }

      const epCard = h('article', { class: 'card' },
        h('h2', { class: 'pill' }, icon('i-clock'), `L2 情景经历与遗忘曲线（${episodes.length}）`),
        epList
      );

      const factList = h('div', { class: 'list' });
      if (!facts.length) {
        factList.append(h('p', { class: 'empty-mini' }, '暂无 L3 精确事实。'));
      } else {
        for (const f of facts) {
          const active = f.state === 'active';
          factList.append(h('div', { class: 'row' },
            h('div', { class: 'row-main' },
              h('b', null, `${f.subject || '事实'} `, h('span', { class: 'tag mute' }, f.category || 'general'), ` v${f.version ?? 1}`),
              h('small', null, f.body || '')
            ),
            h('div', { class: 'row-end' },
              h('span', { class: `tag ${active ? 'ok' : 'mute'}` }, f.state || 'active'),
              h('button', {
                type: 'button',
                class: 'btn ghost sm',
                onclick: () => openFactEditor(f)
              }, '编辑'),
              h('button', {
                type: 'button',
                class: `btn ${active ? 'danger' : 'ghost'} sm`,
                onclick: e => busy(e.currentTarget, async () => {
                  await api(`/api/memory/facts/${encodeURIComponent(f.fact_id)}`, {
                    method: 'PATCH',
                    body: { state: active ? 'disabled' : 'active' }
                  });
                  toast(active ? '已禁用该事实' : '已重新启用该事实', 'ok');
                  await loadObsMemory();
                })
              }, active ? '禁用' : '启用')
            )
          ));
        }
      }

      const factCard = h('article', { class: 'card' },
        h('h2', { class: 'pill' }, icon('i-book'), `L3 精确事实（${facts.length}）`),
        factList
      );

      body.replaceChildren(toolbar, epCard, factCard);
    } catch (err) {
      body.replaceChildren(h('p', { class: 'form-error' }, err.message || '加载记忆失败'));
    }
  }

  function openFactEditor(fact) {
    const ta = h('textarea', { rows: 5, value: fact.body || '' });
    ta.value = fact.body || '';
    const saveBtn = h('button', {
      type: 'button',
      class: 'btn primary',
      onclick: e => busy(e.currentTarget, async () => {
        await api(`/api/memory/facts/${encodeURIComponent(fact.fact_id)}`, {
          method: 'PATCH',
          body: { body: ta.value.trim() }
        });
        $('#detailDialog').close();
        toast('事实已更新', 'ok');
        await loadObsMemory();
      })
    }, '保存修改');
    openDetail(`编辑事实 · ${fact.subject || ''}`, h('div', { class: 'form' },
      h('label', { class: 'field' }, h('span', null, '事实内容'), ta),
      h('div', { class: 'form-actions' }, saveBtn)
    ));
  }

  // ---------- 人格演化与逐行 Diff ----------
  function computeLineDiff(oldText, newText) {
    const a = String(oldText || '').split(/\r?\n/);
    const b = String(newText || '').split(/\r?\n/);
    const m = a.length;
    const n = b.length;
    // 防止极端长文本 O(m*n) 卡顿，常规人格文本约 50-300 行非常快
    if (m * n > 250000) {
      return [
        ...a.map(line => ({ t: 'del', line })),
        ...b.map(line => ({ t: 'add', line }))
      ];
    }
    const dp = Array.from({ length: m + 1 }, () => new Uint16Array(n + 1));
    for (let i = m - 1; i >= 0; i--) {
      for (let j = n - 1; j >= 0; j--) {
        dp[i][j] = a[i] === b[j] ? dp[i + 1][j + 1] + 1 : Math.max(dp[i + 1][j], dp[i][j + 1]);
      }
    }
    const out = [];
    let i = 0;
    let j = 0;
    while (i < m && j < n) {
      if (a[i] === b[j]) {
        out.push({ t: 'ctx', line: a[i] });
        i++; j++;
      } else if (dp[i + 1][j] >= dp[i][j + 1]) {
        out.push({ t: 'del', line: a[i++] });
      } else {
        out.push({ t: 'add', line: b[j++] });
      }
    }
    while (i < m) out.push({ t: 'del', line: a[i++] });
    while (j < n) out.push({ t: 'add', line: b[j++] });
    return out;
  }

  function renderDiffBox(oldText, newText) {
    const diff = computeLineDiff(oldText, newText);
    const box = h('div', { class: 'diff-box' });
    for (const d of diff) {
      const prefix = d.t === 'add' ? '+ ' : d.t === 'del' ? '- ' : '  ';
      box.append(h('div', { class: `diff-line diff-${d.t}` }, prefix + d.line));
    }
    return box;
  }

  async function loadObsPersona() {
    const body = $('#obsBody');
    body.replaceChildren(h('p', { class: 'empty-mini' }, '正在加载人格档案与演化历史…'));
    try {
      const [cur, verRes] = await Promise.all([
        api('/api/persona'),
        api('/api/persona/versions')
      ]);
      const versions = verRes?.items || [];
      const editable = canEditPersona();

      const bodyTa = h('textarea', { rows: 14, readOnly: !editable });
      bodyTa.value = cur?.body || '';
      const reasonInp = h('input', { placeholder: '记录这次人格修订的原因（必填）' });
      const curEditor = cur?.editor_username ? `${cur.editor_username} (${cur.editor_kind || '—'})` : (cur?.editor_kind || '—');

      const curCard = h('article', { class: 'card' },
        h('div', { class: 'card-head' },
          h('h2', { class: 'pill' }, icon('i-book'), `当前生效人格 · v${cur?.current_version ?? 0}`),
          h('div', { class: 'row-end' },
            cur?.has_reference_image ? h('button', {
              type: 'button',
              class: 'btn ghost sm',
              onclick: () => openLightbox(cur.reference_image_url || '/api/persona/reference-image')
            }, '查看角色设定原图') : null,
            h('span', { class: 'tag' }, `修订者：${curEditor}`),
            h('span', { class: 'tag mute' }, fmtDateTime(cur?.updated_at))
          )
        ),
        cur?.reason ? h('p', { class: 'note', style: 'margin-bottom:10px' }, `最近修订说明：${cur.reason}`) : null,
        h('div', { class: 'form' },
          h('label', { class: 'field' }, h('span', null, '人格正文（支持澪自主大幅修订并永久留痕）'), bodyTa),
          editable ? h('label', { class: 'field' }, h('span', null, '修订说明'), reasonInp) : null,
          editable ? h('div', { class: 'form-actions' },
            h('button', {
              type: 'button',
              class: 'btn primary',
              onclick: e => busy(e.currentTarget, async () => {
                const text = bodyTa.value.trim();
                const reason = reasonInp.value.trim() || '管理员手动修订';
                if (!text) throw new Error('人格正文不能为空');
                await api('/api/persona', { method: 'PUT', body: { body: text, reason } });
                toast('已保存为新人格版本', 'ok');
                await loadObsPersona();
              })
            }, '保存为新版本')
          ) : null
        )
      );

      const verMap = new Map(versions.map(v => [v.version, v]));
      const verList = h('div', { class: 'list' });
      if (!versions.length) {
        verList.append(h('p', { class: 'empty-mini' }, '尚无人格历史版本。'));
      } else {
        for (let idx = 0; idx < versions.length; idx++) {
          const v = versions[idx];
          const parent = v.parent_version ? verMap.get(v.parent_version) : versions[idx + 1];
          const vEditor = v.editor_username ? `${v.editor_username} (${v.editor_kind || '—'})` : (v.editor_kind || '—');
          verList.append(h('div', { class: 'row' },
            h('div', { class: 'row-main' },
              h('b', null, `v${v.version} · ${vEditor} `,
                v.version === cur?.current_version ? h('span', { class: 'tag ok' }, '当前') : null
              ),
              h('small', null, `${fmtDateTime(v.created_at)} · ${v.reason || '无说明'} · ${String(v.body || '').length} 字`)
            ),
            h('div', { class: 'row-end' },
              h('button', {
                type: 'button',
                class: 'btn ghost sm',
                onclick: () => openDetail(
                  parent ? `人格 Diff：v${parent.version} → v${v.version}` : `人格全文 · v${v.version}`,
                  h('div', { class: 'form' },
                    h('p', { class: 'note' }, `修订者：${vEditor} · 说明：${v.reason || '无'} · ${fmtDateTime(v.created_at)}`),
                    parent ? renderDiffBox(parent.body, v.body) : h('pre', { class: 'json-pre' }, v.body || '')
                  )
                )
              }, parent ? '查看 Diff' : '查看全文'),
              (editable && v.version !== cur?.current_version) ? h('button', {
                type: 'button',
                class: 'btn sm',
                onclick: async e => {
                  const btn = e.currentTarget;
                  if (!await confirmBox(`回滚到人格 v${v.version}？`, '这会以该版本正文创建一个最新版本号，不会删除任何历史记录。')) return;
                  await busy(btn, async () => {
                    await api('/api/persona/rollback', {
                      method: 'POST',
                      body: { target_version: v.version, reason: `回滚到第 ${v.version} 版` }
                    });
                    toast(`已回滚并生成新版本（源 v${v.version}）`, 'ok');
                    await loadObsPersona();
                  });
                }
              }, '回滚到此版') : null
            )
          ));
        }
      }

      const verCard = h('article', { class: 'card' },
        h('h2', { class: 'pill' }, icon('i-clock'), `人格版本时间线（共 ${versions.length} 版）`),
        verList
      );

      body.replaceChildren(curCard, verCard);
    } catch (err) {
      body.replaceChildren(h('p', { class: 'form-error' }, err.message || '加载人格失败'));
    }
  }

  // ---------- 自主活动与 POI ----------
  async function loadObsInitiative() {
    const body = $('#obsBody');
    body.replaceChildren(h('p', { class: 'empty-mini' }, '正在加载 POI 兴趣点与自主活动…'));
    try {
      const [poiRes, evRes, remRes] = await Promise.all([
        api('/api/initiative/poi?include_archived=false'),
        api('/api/initiative/events?limit=40'),
        api('/api/reminders?status=pending')
      ]);
      const pois = poiRes?.items || [];
      const events = evRes?.items || [];
      const reminders = remRes?.items || [];

      const titleInp = h('input', { required: true, placeholder: '例如：研究某篇有意思的论文 / 给领地写个小工具' });
      const descInp = h('input', { placeholder: '简短描述（可选）' });
      const prioInp = h('input', { type: 'number', min: 1, max: 100, value: '60' });

      const poiForm = h('form', {
        class: 'form',
        onsubmit: e => {
          e.preventDefault();
          busy($('button[type="submit"]', poiForm), async () => {
            await api('/api/initiative/poi', {
              method: 'POST',
              body: {
                title: titleInp.value.trim(),
                description: descInp.value.trim(),
                priority: Number(prioInp.value || 50)
              }
            });
            toast('已添加兴趣点', 'ok');
            await loadObsInitiative();
          });
        }
      },
        h('div', { class: 'grid-2' },
          h('label', { class: 'field' }, h('span', null, '新兴趣点标题'), titleInp),
          h('label', { class: 'field' }, h('span', null, '优先级 (1–100)'), prioInp)
        ),
        h('label', { class: 'field' }, h('span', null, '说明'), descInp),
        h('div', { class: 'form-actions' }, h('button', { type: 'submit', class: 'btn primary sm' }, '添加兴趣点'))
      );

      const poiList = h('div', { class: 'list', style: 'margin-bottom:14px' });
      if (!pois.length) {
        poiList.append(h('p', { class: 'empty-mini' }, '暂无活跃 POI 兴趣点。澪自己也会在对话和探索中往这里记录她想做的事。'));
      } else {
        const nextStatus = { active: 'paused', paused: 'done', done: 'active' };
        for (const p of pois) {
          poiList.append(h('div', { class: 'row' },
            h('div', { class: 'row-main' },
              h('b', null, p.title || '未命名', ' ', h('span', { class: 'tag mute' }, `P${p.priority ?? 50}`)),
              h('small', null, [p.description, p.notes].filter(Boolean).join(' · ') || '无补充说明')
            ),
            h('div', { class: 'row-end' },
              h('span', { class: `tag ${p.status === 'active' ? 'ok' : p.status === 'done' ? 'mute' : 'warn'}` }, p.status || 'active'),
              h('button', {
                type: 'button',
                class: 'btn ghost sm',
                onclick: e => busy(e.currentTarget, async () => {
                  const target = nextStatus[p.status] || 'active';
                  await api(`/api/initiative/poi/${encodeURIComponent(p.poi_id)}`, { method: 'PATCH', body: { status: target } });
                  toast(`状态已切换为 ${target}`, 'ok');
                  await loadObsInitiative();
                })
              }, '切换状态'),
              h('button', {
                type: 'button',
                class: 'btn danger sm',
                onclick: e => busy(e.currentTarget, async () => {
                  await api(`/api/initiative/poi/${encodeURIComponent(p.poi_id)}`, { method: 'DELETE' });
                  toast('已删除兴趣点', 'ok');
                  await loadObsInitiative();
                })
              }, '删除')
            )
          ));
        }
      }

      const poiCard = h('article', { class: 'card' },
        h('div', { class: 'card-head' },
          h('h2', { class: 'pill' }, icon('i-spark'), `POI 兴趣点（${pois.length}）`),
          canEditPersona() ? h('button', {
            type: 'button',
            class: 'btn primary sm',
            onclick: e => busy(e.currentTarget, async () => {
              const r = await api('/api/initiative/trigger-now', { method: 'POST' });
              toast(r?.trace_id ? '已触发一次自主思考！' : '已触发自主检查', 'ok');
              await loadObsInitiative();
            })
          }, icon('i-spark'), '立即触发自主思考') : null
        ),
        poiList,
        poiForm
      );

      const remList = h('div', { class: 'list' });
      if (!reminders.length) {
        remList.append(h('p', { class: 'empty-mini' }, '当前没有待触发的提醒或个人再唤醒。'));
      } else {
        for (const r of reminders) {
          remList.append(h('div', { class: 'row' },
            h('div', { class: 'row-main' },
              h('b', null, r.title || r.prompt || '定时提醒'),
              h('small', null, `计划时间：${fmtDateTime(r.due_at)} · 类型：${r.kind || 'reminder'}`)
            ),
            h('div', { class: 'row-end' },
              h('button', {
                type: 'button',
                class: 'btn danger sm',
                onclick: e => busy(e.currentTarget, async () => {
                  await api(`/api/reminders/${encodeURIComponent(r.reminder_id)}`, { method: 'DELETE' });
                  toast('已取消该提醒', 'ok');
                  await loadObsInitiative();
                })
              }, '取消')
            )
          ));
        }
      }

      const remCard = h('article', { class: 'card' },
        h('h2', { class: 'pill' }, icon('i-bell'), `待触发提醒与再唤醒（${reminders.length}）`),
        remList
      );

      const evList = h('div', { class: 'list' });
      if (!events.length) {
        evList.append(h('p', { class: 'empty-mini' }, '暂无自主活动记录。'));
      } else {
        for (const ev of events) {
          evList.append(h('div', { class: 'row' },
            h('div', { class: 'row-main' },
              h('b', null, `${ev.trigger_kind || 'initiative'} · ${ev.action_taken || ev.skip_reason || '完成检查'}`),
              h('small', null, `${fmtDateTime(ev.triggered_at)} · ${ev.decision_summary || '无摘要'}`)
            ),
            h('div', { class: 'row-end' },
              ev.skip_reason ? h('span', { class: 'tag mute' }, '跳过') : h('span', { class: 'tag ok' }, '已行动'),
              ev.trace_id ? h('button', {
                type: 'button',
                class: 'btn ghost sm',
                onclick: () => inspectTrace(ev.trace_id)
              }, icon('i-eye'), '透视') : null
            )
          ));
        }
      }

      const evCard = h('article', { class: 'card' },
        h('h2', { class: 'pill' }, icon('i-clock'), '自主唤醒时间线'),
        evList
      );

      body.replaceChildren(poiCard, remCard, evCard);
    } catch (err) {
      body.replaceChildren(h('p', { class: 'form-error' }, err.message || '加载自主活动失败'));
    }
  }

  // ---------- 全系统操作审计留痕 ----------
  async function loadObsAudit() {
    const body = $('#obsBody');
    body.replaceChildren(h('p', { class: 'empty-mini' }, '正在加载全系统操作审计记录…'));
    try {
      const qs = new URLSearchParams({ limit: '100' });
      if (S.obsAuditActor) qs.set('actor', S.obsAuditActor);
      const res = await api('/api/audit-logs?' + qs.toString());
      const items = res?.items || [];

      const actorInp = h('input', {
        value: S.obsAuditActor,
        placeholder: '按操作账号筛选（例如 Wang125510 / Gemini / 御坂澪）',
        onkeydown: e => { if (e.key === 'Enter') { S.obsAuditActor = actorInp.value.trim(); loadObsAudit(); } }
      });

      const quickActors = ['', 'Wang125510', 'Gemini', '御坂澪', 'root'];
      const toolbar = h('article', { class: 'card' },
        h('div', { class: 'card-head' },
          h('h2', { class: 'pill' }, icon('i-shield'), `操作留痕审计（${items.length} 条）`),
          h('button', { type: 'button', class: 'btn ghost sm', onclick: loadObsAudit }, icon('i-refresh'), '刷新')
        ),
        h('div', { class: 'chips', style: 'margin-bottom:10px' }, quickActors.map(a =>
          h('button', {
            type: 'button',
            class: `chip${S.obsAuditActor === a ? '' : ' mute'}`,
            style: 'cursor:pointer',
            onclick: () => { S.obsAuditActor = a; loadObsAudit(); }
          }, a || '全部操作者')
        )),
        h('div', { class: 'grid-2' },
          h('label', { class: 'field' }, h('span', null, '自定义账号名筛选'), actorInp),
          h('div', { class: 'form-actions', style: 'align-items:flex-end' },
            h('button', {
              type: 'button',
              class: 'btn ghost sm',
              onclick: () => { S.obsAuditActor = actorInp.value.trim(); loadObsAudit(); }
            }, '筛选')
          )
        )
      );

      const list = h('div', { class: 'list' });
      if (!items.length) {
        list.append(h('p', { class: 'empty-mini' }, '当前条件下暂无操作审计记录。'));
      } else {
        for (const row of items) {
          const roleCls = row.actor_role === 'root' ? 'ok' : row.actor_role === 'mio' ? 'warn' : '';
          list.append(h('div', { class: 'row' },
            h('div', { class: 'row-main' },
              h('b', null, row.summary || row.action),
              h('small', null, `${fmtDateTime(row.created_at)} · 动作 ${row.action}${row.target_id ? ' · 目标 ' + row.target_id : ''}`)
            ),
            h('div', { class: 'row-end' },
              h('span', { class: `tag ${roleCls}` }, `${row.actor_username} (${row.actor_role})`),
              h('button', {
                type: 'button',
                class: 'btn ghost sm',
                onclick: () => openDetail(`审计明细 · ${row.action}`, h('div', { class: 'form' },
                  h('p', { class: 'note' }, `操作人：${row.actor_username} (${row.actor_role}) · 时间：${fmtDateTime(row.created_at)}`),
                  h('p', null, row.summary || ''),
                  h('pre', { class: 'json-pre' }, JSON.stringify(row.detail ?? {}, null, 2))
                ))
              }, '明细')
            )
          ));
        }
      }

      body.replaceChildren(toolbar, h('article', { class: 'card' },
        h('h2', { class: 'pill' }, icon('i-clock'), '变更时间线（区分你、Gemini、Root 与御坂澪的全部修改）'),
        list
      ));
    } catch (err) {
      body.replaceChildren(h('p', { class: 'form-error' }, err.message || '加载审计记录失败'));
    }
  }

  // ---------- 权限审批中心 ----------
  let awScopeSeg;
  let awDurationSeg;

  function startAwTimer() {
    stopAwTimer();
    S.awTimer = setInterval(() => {
      if (!S.activeAutoWindow) {
        stopAwTimer();
        return;
      }
      const exp = parseDate(S.activeAutoWindow.expires_at);
      if (!exp || exp.getTime() <= Date.now()) {
        S.activeAutoWindow = null;
        stopAwTimer();
        updateAutoWindowUi();
        updateApprovalBadge();
        return;
      }
      const badge = $('#awBadge');
      if (badge) badge.textContent = `生效中 · 剩余 ${fmtCountdown(S.activeAutoWindow.expires_at)}`;
    }, 1000);
  }

  function stopAwTimer() {
    if (S.awTimer) {
      clearInterval(S.awTimer);
      S.awTimer = null;
    }
  }

  function updateAutoWindowUi() {
    const w = S.activeAutoWindow;
    const badge = $('#awBadge');
    const desc = $('#awDesc');
    const revoke = $('#awRevoke');
    if (!badge) return;
    if (w && parseDate(w.expires_at)?.getTime() > Date.now()) {
      const scopeLabel = w.scope === 'all_tools' ? '全部工具（高权）' : '仅领地外只读';
      badge.className = w.scope === 'all_tools' ? 'tag warn' : 'tag ok';
      badge.textContent = `生效中 · 剩余 ${fmtCountdown(w.expires_at)}`;
      desc.textContent = `当前窗口范围：${scopeLabel} · 截止 ${fmtDateTime(w.expires_at)} · 说明：${w.reason || '无'}`;
      revoke.hidden = false;
      startAwTimer();
    } else {
      S.activeAutoWindow = null;
      badge.className = 'tag mute';
      badge.textContent = '未开启';
      desc.textContent = '开启后可在指定时间内自动放行匹配范围的操作，倒计时结束自动关闭，随时可一键急停。';
      revoke.hidden = true;
      stopAwTimer();
    }
  }

  async function loadApprovals() {
    const list = $('#approvalsList');
    list.replaceChildren(h('p', { class: 'empty-mini' }, '正在加载审批记录…'));
    try {
      const res = await api('/api/approvals?limit=60');
      const items = res?.items || [];
      S.activeAutoWindow = res?.active_auto_window || null;
      S.unreadApprovals = items.filter(x => x.status === 'pending').length;
      updateApprovalBadge();
      updateAutoWindowUi();

      list.replaceChildren();
      if (!items.length) {
        list.append(h('p', { class: 'empty-mini' }, '暂无审批请求。当澪需要访问领地外路径或执行本机高权操作时，会立刻推送到这里。'));
        return;
      }

      const statusMeta = {
        pending: ['待处理', 'warn'],
        approved: ['已批准', 'ok'],
        auto_approved: ['自动放行', 'ok'],
        denied: ['已拒绝', 'err'],
        expired: ['已超时', 'mute']
      };

      for (const a of items) {
        const [stLabel, stCls] = statusMeta[a.status] || [a.status, 'mute'];
        const pending = a.status === 'pending';
        list.append(h('div', { class: 'row' },
          h('div', { class: 'row-main' },
            h('b', null, `${a.tool_name} · ${a.scope_summary || '敏感操作'}`),
            h('small', null, `${a.reason || '未说明理由'} · 创建于 ${fmtDateTime(a.created_at)}${a.resolved_by_username ? ` · 操作人 ${a.resolved_by_username}` : ''}${pending ? ` · 截止 ${fmtDateTime(a.expires_at)}` : ''}`)
          ),
          h('div', { class: 'row-end' },
            h('span', { class: `tag ${stCls}` }, stLabel),
            h('button', {
              type: 'button',
              class: 'btn ghost sm',
              onclick: () => openDetail(`审批详情 · ${a.tool_name}`, h('div', { class: 'form' },
                h('p', { class: 'note' }, a.reason || '无说明'),
                h('pre', { class: 'json-pre' }, JSON.stringify(a.arguments ?? {}, null, 2)),
                a.trace_id ? h('button', {
                  type: 'button',
                  class: 'btn ghost sm',
                  onclick: () => { $('#detailDialog').close(); inspectTrace(a.trace_id); }
                }, '查看对应回合透视') : null
              ))
            }, '参数'),
            pending ? h('button', {
              type: 'button',
              class: 'btn danger sm',
              onclick: e => busy(e.currentTarget, () => resolveApproval(a.approval_id, 'deny'))
            }, '拒绝') : null,
            pending ? h('button', {
              type: 'button',
              class: 'btn primary sm',
              onclick: e => busy(e.currentTarget, () => resolveApproval(a.approval_id, 'approve'))
            }, '批准') : null
          )
        ));
      }
    } catch (err) {
      list.replaceChildren(h('p', { class: 'form-error' }, err.message || '加载审批失败'));
    }
  }

  // ---------- 系统、插件与可视化热配置 ----------
  const HOT_CONFIG_SCHEMA = [
    { section: 'initiative', key: 'enabled', label: '启用自主活动节律', desc: '允许澪在活跃时段根据兴趣点自主思考与联系', type: 'bool' },
    { section: 'initiative', key: 'active_start', label: '活跃开始时间', desc: '本地时间 HH:MM（如 09:00）', type: 'text' },
    { section: 'initiative', key: 'active_end', label: '活跃结束时间', desc: '本地时间 HH:MM（如 23:30）', type: 'text' },
    { section: 'initiative', key: 'min_interval_minutes', label: '自主最小间隔（分）', desc: '两次自主唤醒的最短间隔', type: 'int' },
    { section: 'initiative', key: 'max_interval_minutes', label: '自主最大间隔（分）', desc: '两次自主唤醒的最长间隔', type: 'int' },
    { section: 'initiative', key: 'min_idle_minutes', label: '安静空闲门槛（分）', desc: '聊天停歇多久后才允许自主思考', type: 'int' },
    { section: 'initiative', key: 'unreplied_soft_limit', label: '未回复温和上限', desc: '连续未回复多少条后进入冷却（绝不永久锁死）', type: 'int' },
    { section: 'initiative', key: 'unreplied_cooldown_minutes', label: '未回复冷却（分）', desc: '触发温和上限后的退避时长', type: 'int' },
    { section: 'memory', key: 'consolidation_enabled', label: '启用异步记忆整理', desc: '闲时提取 L2 三层情景记忆与 L3 事实', type: 'bool' },
    { section: 'memory', key: 'idle_seconds', label: '整理闲置阈值（秒）', desc: '对话安静多少秒后启动整理', type: 'int' },
    { section: 'memory', key: 'batch_size', label: '单批整理消息数', desc: '每次整理最多处理的未整理消息条数', type: 'int' },
    { section: 'memory', key: 'daily_consolidation_cap', label: '每日整理上限', desc: '保护模型调用额度的每日硬顶', type: 'int' },
    { section: 'memory', key: 'vivid_threshold', label: '清晰档阈值 (vivid)', desc: '0–1 之间，如 0.65', type: 'float' },
    { section: 'memory', key: 'hazy_threshold', label: '模糊档阈值 (hazy)', desc: '0–1 之间，如 0.30', type: 'float' },
    { section: 'memory', key: 'faint_threshold', label: '微弱档阈值 (faint)', desc: '0–1 之间，低于此值不再主动注入', type: 'float' },
    { section: 'chat', key: 'debounce_ms', label: '连发防抖（毫秒）', desc: '合并短时间连续发送的多条消息', type: 'int' },
    { section: 'chat', key: 'max_debounce_ms', label: '最大合并等待（毫秒）', desc: '连续发消息时的最长等待时间', type: 'int' },
    { section: 'chat', key: 'recent_window_size', label: '超短期记忆窗口', desc: '每轮直接携带的最近消息条数', type: 'int' },
    { section: 'quotas', key: 'guest_per_person_daily', label: '访客单人日额度', desc: '每位 guest 每日可对话次数', type: 'int' },
    { section: 'quotas', key: 'guest_shared_pool_daily', label: '访客共享日总池', desc: '全部 guest 每日共享总调用上限', type: 'int' },
    { section: 'storage', key: 'attachments_warn_mib', label: '附件体积预警（MiB）', desc: '达到阈值后在面板发出温和提醒', type: 'int' },
    { section: 'storage', key: 'external_cache_days', label: '外部缓存保留天数', desc: '外部缓存清理周期', type: 'int' },
    { section: 'plugins', key: 'web_search', label: '工具：网页抓取', desc: '允许使用 web_fetch 读取网页', type: 'bool' },
    { section: 'plugins', key: 'python_exec', label: '工具：Python 执行', desc: '允许在领地内运行 Python', type: 'bool' },
    { section: 'plugins', key: 'documents', label: '工具：文档读写', desc: '允许在领地内读写文档', type: 'bool' },
    { section: 'plugins', key: 'shell_exec', label: '工具：Shell 命令', desc: '允许申请执行终端命令（领地外需审批）', type: 'bool' }
  ];

  async function loadSystem() {
    try {
      const status = await api('/api/status');
      renderSystemStatus(status);
      const adminBox = $('#adminControls');
      adminBox.hidden = !isAdmin();
      if (isAdmin()) {
        const [cfg, deliv, logs] = await Promise.all([
          api('/api/config'),
          api('/api/deliveries?limit=30'),
          api('/api/logs?source=host&lines=200')
        ]);
        renderHotConfig(cfg);
        renderDeliveries(deliv?.items || []);
        $('#logLines').textContent = (logs?.lines || []).join('\n') || '暂无日志输出。';
      }
    } catch (err) {
      toast(err.message || '加载运行状态失败', 'err');
    }
  }

  function renderSystemStatus(st) {
    const cards = $('#statCards');
    const host = st.host || {};
    const eng = st.engine || {};
    const q = st.queues || {};
    const u = st.usage_today || {};
    const stor = st.storage || {};

    const stat = (ic, label, val, sub, cls = '') => h('div', { class: 'stat' },
      h('div', { class: `stat-icon ${cls}` }, icon(ic)),
      h('div', { class: 'stat-body' },
        h('span', null, label),
        h('b', null, val),
        h('small', null, sub)
      )
    );

    cards.replaceChildren(
      stat('i-server', '宿主进程', `${host.platform || 'os'} · v${host.version || '1.0'}`, `PID ${host.pid ?? '—'} · 运行 ${fmtDur(host.uptime_sec)} · ${host.memory_mib ?? 0} MiB`, 'ok'),
      stat('i-cpu', '模型内核', eng.ready ? (eng.name || '就绪') : '未就绪', `阶段 ${eng.stage || 'idle'} · 活跃作用域 ${eng.active_scopes ?? 0}`, eng.ready ? 'ok' : 'warn'),
      stat('i-pulse', '今日对话与自主', `${u.chat_calls ?? 0} 次对话`, `自主 ${u.initiative_calls ?? 0} · 提醒 ${u.reminder_calls ?? 0} · 待审批 ${q.pending_approvals ?? 0}`),
      stat('i-db', '本地存储', fmtBytes(stor.db_bytes), `附件 ${fmtBytes(stor.attachments_bytes)} / 预警 ${fmtBytes(stor.attachments_warn_bytes)}`)
    );

    const usageBox = $('#usageBox');
    const memUsed = Number(u.memory_consolidation_calls || 0);
    const memCap = Math.max(1, Number(u.memory_consolidation_cap || 20));
    const memPct = Math.min(100, Math.round((memUsed / memCap) * 100));

    const gUsed = Number(u.guest_shared_used || 0);
    const gCap = Math.max(1, Number(u.guest_shared_cap || 50));
    const gPct = Math.min(100, Math.round((gUsed / gCap) * 100));

    usageBox.replaceChildren(
      h('div', { class: 'form' },
        h('div', null,
          h('div', { class: 'card-head', style: 'margin-bottom:6px' },
            h('span', { class: 'note' }, `记忆整理预算（${u.day_key || '今日'}）`),
            h('b', { style: 'font-size:13px' }, `${memUsed} / ${memCap}`)
          ),
          h('div', { class: 'meter' }, h('div', { class: `bar ${memPct > 85 ? 'warn' : 'ok'}`, style: `width:${memPct}%` }))
        ),
        h('div', null,
          h('div', { class: 'card-head', style: 'margin-bottom:6px' },
            h('span', { class: 'note' }, '访客共享日总池'),
            h('b', { style: 'font-size:13px' }, `${gUsed} / ${gCap}`)
          ),
          h('div', { class: 'meter' }, h('div', { class: `bar ${gPct > 85 ? 'warn' : ''}`, style: `width:${gPct}%` }))
        ),
        h('div', { class: 'kv', style: 'margin-top:4px' },
          h('span', null, '排队消息'), h('b', null, String(q.queued_messages ?? 0)),
          h('span', null, '待投递回执'), h('b', null, String(q.pending_deliveries ?? 0)),
          h('span', null, '待触发提醒'), h('b', null, String(q.pending_reminders ?? 0))
        )
      )
    );

    const chBox = $('#channelsBox');
    const channels = st.channels || [];
    chBox.replaceChildren();
    if (!channels.length) {
      chBox.append(h('p', { class: 'empty-mini' }, '当前仅运行 WebUI 核心，未挂载任何外部通道插件（如 QQ / Telegram）。需要时可在配置中挂载插件程序集。'));
    } else {
      for (const c of channels) {
        const ok = c.state === 'connected';
        const urlMatch = String(c.detail || '').match(/https:\/\/[^\s]+/i);
        const row = h('div', { class: 'row' },
          h('div', { class: 'row-main' },
            h('b', null, c.display_name || c.channel_id),
            h('small', null, c.last_error || c.detail || c.state || '—')
          ),
          h('div', { class: 'row-end' },
            urlMatch ? h('a', {
              class: 'btn ghost sm',
              href: urlMatch[0],
              target: '_blank',
              rel: 'noopener noreferrer'
            }, '打开公网') : null,
            h('span', { class: `tag ${ok ? 'ok' : c.enabled ? 'warn' : 'mute'}` }, c.state || (c.enabled ? '已启用' : '已停用')),
            isAdmin() ? h('button', {
              type: 'button',
              class: 'btn ghost sm',
              disabled: !c.enabled,
              onclick: e => busy(e.currentTarget, async () => {
                await api(`/api/channels/${encodeURIComponent(c.channel_id)}/reconnect`, { method: 'POST' });
                toast(`已触发 ${c.channel_id} 重连`, 'ok');
                await loadSystem();
              })
            }, '重连') : null,
            isAdmin() ? h('input', {
              type: 'checkbox',
              class: 'switch',
              checked: !!c.enabled,
              title: c.enabled ? '停用通道' : '启用通道',
              onchange: async e => {
                const sw = e.currentTarget;
                sw.disabled = true;
                try {
                  await api(`/api/channels/${encodeURIComponent(c.channel_id)}/toggle`, {
                    method: 'POST',
                    body: { enabled: sw.checked }
                  });
                  toast(`${c.channel_id} 已${sw.checked ? '启用' : '停用'}`, 'ok');
                  await loadSystem();
                } catch (err) {
                  sw.checked = !sw.checked;
                  toast(err.message || '切换失败', 'err');
                } finally {
                  sw.disabled = false;
                }
              }
            }) : null
          )
        );
        chBox.append(row);
      }
    }
  }

  function renderDeliveries(items) {
    const box = $('#deliveriesBox');
    box.replaceChildren();
    if (!items.length) {
      box.append(h('p', { class: 'empty-mini' }, '暂无外部投递记录。'));
      return;
    }
    for (const d of items) {
      const retryable = d.status === 'failed' || d.status === 'queued';
      const ok = d.status === 'accepted' || d.status === 'delivered';
      box.append(h('div', { class: 'row' },
        h('div', { class: 'row-main' },
          h('b', null, `${d.channel_instance_id || d.channel_type || 'channel'} · ${d.meaning || d.status}`),
          h('small', null, `${fmtDateTime(d.updated_at)}${d.error_message ? ' · ' + d.error_message : ''}`)
        ),
        h('div', { class: 'row-end' },
          h('span', { class: `tag ${ok ? 'ok' : retryable ? 'err' : 'warn'}` }, d.status),
          retryable ? h('button', {
            type: 'button',
            class: 'btn ghost sm',
            onclick: e => busy(e.currentTarget, async () => {
              await api(`/api/deliveries/${encodeURIComponent(d.delivery_id)}/retry`, { method: 'POST' });
              toast('已重新发起投递', 'ok');
              await loadSystem();
            })
          }, '重试') : null
        )
      ));
    }
  }

  function renderHotConfig(cfg) {
    const box = $('#hotConfigFields');
    box.replaceChildren();
    for (const item of HOT_CONFIG_SCHEMA) {
      const val = cfg?.[item.section]?.[item.key];
      let input;
      if (item.type === 'bool') {
        input = h('input', {
          type: 'checkbox',
          class: 'switch',
          checked: !!val,
          dataset: { sec: item.section, key: item.key, kind: 'bool' }
        });
      } else {
        input = h('input', {
          type: item.type === 'text' ? 'text' : 'number',
          step: item.type === 'float' ? '0.05' : '1',
          value: val == null ? '' : String(val),
          style: 'width:96px;padding:6px 10px;border:1px solid var(--line);border-radius:10px;text-align:right;font:inherit;color:var(--ink)',
          dataset: { sec: item.section, key: item.key, kind: item.type }
        });
      }
      box.append(h('div', { class: 'opt' },
        h('div', null, h('b', null, item.label), h('small', null, item.desc)),
        input
      ));
    }
  }

  async function saveHotConfig() {
    const patch = {};
    for (const el of $$('[data-sec]', $('#hotConfigFields'))) {
      const sec = el.dataset.sec;
      const key = el.dataset.key;
      const kind = el.dataset.kind;
      patch[sec] = patch[sec] || {};
      if (kind === 'bool') {
        patch[sec][key] = el.checked;
      } else if (kind === 'int') {
        const n = parseInt(el.value, 10);
        if (Number.isNaN(n)) throw new Error(`${sec}.${key} 必须是整数`);
        patch[sec][key] = n;
      } else if (kind === 'float') {
        const n = parseFloat(el.value);
        if (Number.isNaN(n)) throw new Error(`${sec}.${key} 必须是数字`);
        patch[sec][key] = n;
      } else {
        patch[sec][key] = el.value.trim();
      }
    }
    const updated = await api('/api/config', { method: 'PATCH', body: patch });
    renderHotConfig(updated);
    toast('热配置已保存并立即生效', 'ok');
  }

  // ---------- 账号与多入口管理（仅 root） ----------
  let naRoleSeg;
  let nbTypeSeg;

  async function loadAdmin() {
    if (!canManageAdmin()) return;
    try {
      const data = await api('/api/admin/overview');
      const accounts = data?.accounts || [];
      const persons = data?.persons || [];
      const bindings = data?.bindings || [];
      const personMap = new Map(persons.map(p => [p.person_id, p]));

      const table = h('table', { class: 'accounts' },
        h('thead', null, h('tr', null,
          h('th', null, '账号名'),
          h('th', null, '角色'),
          h('th', null, '关联人物'),
          h('th', null, '状态'),
          h('th', null, '创建时间'),
          h('th', null, '操作')
        )),
        h('tbody', null, accounts.map(acc => {
          const p = acc.person_id ? personMap.get(acc.person_id) : null;
          return h('tr', null,
            h('td', null, h('b', null, acc.username)),
            h('td', null, h('span', { class: 'role-pill' }, acc.role)),
            h('td', null, p ? `${p.display_name || p.preferred_name || p.person_id}` : '—'),
            h('td', null, h('span', { class: `tag ${acc.disabled ? 'err' : 'ok'}` }, acc.disabled ? '已禁用' : '正常')),
            h('td', null, fmtDateTime(acc.created_at)),
            h('td', null,
              acc.account_id === S.me.account_id
                ? h('span', { class: 'note' }, '当前账号')
                : h('div', { class: 'row-end' },
                    h('button', {
                      type: 'button',
                      class: `btn ${acc.disabled ? 'ghost' : 'danger'} sm`,
                      onclick: e => busy(e.currentTarget, async () => {
                        await api(`/api/admin/accounts/${encodeURIComponent(acc.account_id)}`, {
                          method: 'PATCH',
                          body: { disabled: !acc.disabled }
                        });
                        toast(acc.disabled ? '账号已重新启用' : '账号已禁用并踢出旧会话', 'ok');
                        await loadAdmin();
                      })
                    }, acc.disabled ? '启用' : '禁用')
                  )
            )
          );
        }))
      );
      $('#adminAccounts').replaceChildren(table);

      const sel = $('#nbPerson');
      sel.replaceChildren();
      for (const p of persons) {
        sel.append(h('option', { value: p.person_id }, `${p.display_name || p.preferred_name || '未命名'} (${p.person_id.slice(0, 8)})`));
      }

      const bList = $('#adminBindings');
      bList.replaceChildren();
      if (!bindings.length) {
        bList.append(h('p', { class: 'empty-mini' }, '尚无外部通道绑定。'));
      } else {
        for (const b of bindings) {
          const p = personMap.get(b.person_id);
          const active = b.active !== false && !b.revoked_at;
          bList.append(h('div', { class: 'row' },
            h('div', { class: 'row-main' },
              h('b', null, `${p?.display_name || b.person_id} ⇄ ${b.channel_type}:${b.external_user_id}`),
              h('small', null, `实例 ${b.channel_instance_id} · 创建于 ${fmtDateTime(b.created_at)}${b.revoked_at ? ' · 已于 ' + fmtDateTime(b.revoked_at) + ' 撤销' : ''}`)
            ),
            h('div', { class: 'row-end' },
              h('span', { class: `tag ${active ? 'ok' : 'mute'}` }, active ? '生效中' : '已软撤销'),
              active ? h('button', {
                type: 'button',
                class: 'btn danger sm',
                onclick: async e => {
                  const btn = e.currentTarget;
                  if (!await confirmBox('软撤销此外部绑定？', '撤销后该外部账号不再关联此人物，但历史对话归属会完整保留。', true)) return;
                  await busy(btn, async () => {
                    await api(`/api/admin/bindings/${encodeURIComponent(b.binding_id)}`, { method: 'DELETE' });
                    toast('已软撤销该绑定', 'ok');
                    await loadAdmin();
                  });
                }
              }, '软撤销') : null
            )
          ));
        }
      }
    } catch (err) {
      toast(err.message || '加载账号管理失败', 'err');
    }
  }

  // ---------- 登录与启动 ----------
  async function enterApp(me) {
    S.me = me;
    S.unreadApprovals = Number(me.unread_approvals || 0);
    S.activeAutoWindow = me.active_auto_approval || null;

    $('#meName').textContent = me.display_name || me.username;
    $('#meRole').textContent = ROLE_LABEL[me.role] || me.role;
    $('#boot').hidden = true;
    $('#login').hidden = true;
    $('#app').hidden = false;

    renderNav();
    updateAutoWindowUi();
    connectWs();

    await loadConversations();

    const hashView = location.hash.replace(/^#/, '');
    const initial = allowedViews().includes(hashView) ? hashView : allowedViews()[0];
    switchView(initial, true);

    if (isAdmin() && S.unreadApprovals > 0) {
      try {
        const res = await api('/api/approvals?status=pending&limit=1');
        if (res?.items?.[0]) renderApprovalToast(res.items[0]);
      } catch {}
    }
  }

  async function boot() {
    try {
      const me = await api('/api/auth/me', { allow401: true });
      await enterApp(me);
    } catch {
      $('#boot').hidden = true;
      $('#app').hidden = true;
      $('#login').hidden = false;
      $('#account').focus();
    }
  }

  async function doLogout() {
    try { await api('/api/auth/logout', { method: 'POST', allow401: true }); } catch {}
    S.me = null;
    closeWs();
    stopAwTimer();
    $('#approvalToast').hidden = true;
    $('#app').hidden = true;
    $('#login').hidden = false;
    $('#password').value = '';
    $('#loginError').textContent = '';
    $('#account').focus();
  }

  // ---------- 事件绑定 ----------
  function bindEvents() {
    $('#loginForm').addEventListener('submit', e => {
      e.preventDefault();
      $('#loginError').textContent = '';
      busy($('#loginBtn'), async () => {
        try {
          await api('/api/auth/login', {
            method: 'POST',
            allow401: true,
            body: {
              username: $('#account').value.trim(),
              password: $('#password').value
            }
          });
          const me = await api('/api/auth/me');
          await enterApp(me);
        } catch (err) {
          $('#loginError').textContent = err.message || '登录失败';
        }
      });
    });

    $('#logout').addEventListener('click', doLogout);
    $('#logoutMobile').addEventListener('click', doLogout);

    // 聊天输入与拖拽/粘贴
    const inp = $('#input');
    inp.addEventListener('input', syncInputUi);
    inp.addEventListener('compositionstart', () => { S.composing = true; });
    inp.addEventListener('compositionend', () => { S.composing = false; });
    inp.addEventListener('keydown', e => {
      if (e.key === 'Enter' && !e.shiftKey && !S.composing && !e.isComposing) {
        e.preventDefault();
        if (!$('#send').disabled) sendChatMessage();
      }
    });
    inp.addEventListener('paste', e => {
      const files = [...(e.clipboardData?.files || [])];
      if (files.length) {
        e.preventDefault();
        addFiles(files);
      }
    });

    $('#composer').addEventListener('submit', e => {
      e.preventDefault();
      sendChatMessage();
    });
    $('#attach').addEventListener('click', () => $('#picker').click());
    $('#picker').addEventListener('change', e => {
      if (e.target.files?.length) addFiles(e.target.files);
      e.target.value = '';
    });

    const composer = $('#composer');
    let dragDepth = 0;
    composer.addEventListener('dragenter', e => { e.preventDefault(); dragDepth++; composer.classList.add('drag'); });
    composer.addEventListener('dragover', e => { e.preventDefault(); });
    composer.addEventListener('dragleave', () => { dragDepth = Math.max(0, dragDepth - 1); if (!dragDepth) composer.classList.remove('drag'); });
    composer.addEventListener('drop', e => {
      e.preventDefault();
      dragDepth = 0;
      composer.classList.remove('drag');
      if (e.dataTransfer?.files?.length) addFiles(e.dataTransfer.files);
    });

    $('#thread').addEventListener('scroll', () => {
      $('#toBottom').hidden = isNearBottom();
    });
    $('#toBottom').addEventListener('click', () => scrollThread(true));

    // 观测台子导航
    seg($('#obsSeg'), v => {
      S.obsTab = v;
      loadObservatory();
    });

    // 审批中心控件
    awScopeSeg = seg($('#awScope'));
    awDurationSeg = seg($('#awDuration'));
    $('#refreshApprovals').addEventListener('click', loadApprovals);

    $('#awOpen').addEventListener('click', async e => {
      const btn = e.currentTarget;
      const scope = awScopeSeg.value;
      const minutes = parseInt(awDurationSeg.value, 10) || 60;
      const reason = $('#awReason').value.trim() || '管理员开启限时自动批准';
      if (scope === 'all_tools') {
        const ok = await confirmBox(
          '确认开启「全部工具（高权）」自动批准？',
          `在接下来的 ${minutes} 分钟内，澪执行所有领地外与本机工具操作都将被自动放行，直到倒计时结束或你点击一键急停。`,
          true
        );
        if (!ok) return;
      }
      await busy(btn, async () => {
        const w = await api('/api/approvals/auto-window', {
          method: 'POST',
          body: { duration_minutes: minutes, scope, reason }
        });
        S.activeAutoWindow = w;
        updateAutoWindowUi();
        updateApprovalBadge();
        toast(`已开启 ${minutes} 分钟限时自动批准窗口`, 'ok');
        await loadApprovals();
      });
    });

    $('#awRevoke').addEventListener('click', e => busy(e.currentTarget, async () => {
      await api('/api/approvals/auto-window', { method: 'DELETE' });
      S.activeAutoWindow = null;
      updateAutoWindowUi();
      updateApprovalBadge();
      toast('已急停撤销自动批准窗口', 'ok');
      await loadApprovals();
    }));

    // 系统与热配置
    $('#refreshSystem').addEventListener('click', loadSystem);
    $('#reloadLogs').addEventListener('click', e => busy(e.currentTarget, async () => {
      const logs = await api('/api/logs?source=host&lines=200');
      $('#logLines').textContent = (logs?.lines || []).join('\n') || '暂无日志输出。';
      toast('日志已刷新', 'ok');
    }));
    $('#hotConfigForm').addEventListener('submit', e => {
      e.preventDefault();
      busy($('#saveHotConfig'), saveHotConfig);
    });
    $('#btnKernel').addEventListener('click', async e => {
      const btn = e.currentTarget;
      if (!await confirmBox('重启模型内核？', '会重置当前运行中的 DSH / API 会话；若澪正在回复则会返回冲突提示。')) return;
      await busy(btn, async () => {
        await api('/api/control/restart-kernel', { method: 'POST' });
        toast('模型内核已重启', 'ok');
        await loadSystem();
      });
    });
    $('#btnHost').addEventListener('click', async e => {
      const btn = e.currentTarget;
      if (!await confirmBox('优雅重启宿主？', '宿主将以退出码 75 退出，若由托盘或系统服务托管将自动拉起。', true)) return;
      await busy(btn, async () => {
        await api('/api/control/restart-host', { method: 'POST' });
        toast('已发送宿主重启指令，请稍候片刻…', 'info');
      });
    });

    // 账号与绑定（root）
    naRoleSeg = seg($('#naRole'));
    nbTypeSeg = seg($('#nbType'), v => {
      $('#nbInstance').value = v === 'telegram' ? 'tg-main' : 'qq-main';
    });
    $('#refreshAdmin').addEventListener('click', loadAdmin);
    $('#newAccForm').addEventListener('submit', e => {
      e.preventDefault();
      busy($('button[type="submit"]', e.currentTarget), async () => {
        const username = $('#naUser').value.trim();
        const display = $('#naDisplay').value.trim() || username;
        const password = $('#naPass').value;
        await api('/api/admin/accounts', {
          method: 'POST',
          body: { username, password, role: naRoleSeg.value, display_name: display, preferred_name: display }
        });
        $('#naUser').value = '';
        $('#naDisplay').value = '';
        $('#naPass').value = '';
        toast(`已创建账号 ${username}`, 'ok');
        await loadAdmin();
      });
    });
    $('#newBindForm').addEventListener('submit', e => {
      e.preventDefault();
      busy($('button[type="submit"]', e.currentTarget), async () => {
        await api('/api/admin/bindings', {
          method: 'POST',
          body: {
            person_id: $('#nbPerson').value,
            channel_type: nbTypeSeg.value,
            channel_instance_id: $('#nbInstance').value.trim(),
            external_user_id: $('#nbExtId').value.trim()
          }
        });
        $('#nbExtId').value = '';
        toast('已添加外部通道绑定', 'ok');
        await loadAdmin();
      });
    });

    // 弹窗关闭
    $('#detailClose').addEventListener('click', () => $('#detailDialog').close());
    $('#lightbox').addEventListener('click', e => {
      if (e.target === $('#lightbox')) $('#lightbox').close();
    });

    window.addEventListener('hashchange', () => {
      if (!S.me) return;
      const v = location.hash.replace(/^#/, '');
      if (v && v !== S.view && allowedViews().includes(v)) switchView(v, false);
    });
  }

  bindEvents();
  boot();
})();
