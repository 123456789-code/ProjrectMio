import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Send,
  Paperclip,
  Search,
  Eye,
  Reply,
  X,
  RotateCcw,
  FileText,
  Download,
  Lock,
  PanelLeft,
  Sparkles,
  CheckCheck,
  AlertTriangle,
  Clock,
  Loader2,
  ChevronUp,
  ChevronDown,
  MessageSquare,
  Users,
} from 'lucide-react';
import { api, ApiError } from '../lib/api';
import { mioSocket } from '../lib/ws';
import { channelLabel, formatBytes, formatTime, uuid } from '../lib/format';
import { MarkdownView } from '../components/MarkdownView';
import { Lightbox } from '../components/Lightbox';
import { useToast } from '../components/Toast';
import type {
  ChatMessage,
  ConversationItem,
  DeliveryItem,
  MeProfile,
  MioState,
  MioUnsentEvent,
} from '../types/api';

interface ChatViewProps {
  me: MeProfile;
  mioState: MioState;
  mioDetail: string | null;
  unsentEvent: MioUnsentEvent | null;
  onDismissUnsent: () => void;
  onInspectTrace: (traceId: string) => void;
}

const MAX_FILES = 8;
const MAX_TOTAL_BYTES = 20 * 1024 * 1024;

interface StagedFile {
  id: string;
  file: File;
  previewUrl: string | null;
}

export const ChatView: React.FC<ChatViewProps> = ({
  me,
  mioState,
  mioDetail,
  unsentEvent,
  onDismissUnsent,
  onInspectTrace,
}) => {
  const toast = useToast();
  const isOwner = me.role === 'owner';

  const [conversations, setConversations] = useState<ConversationItem[]>([]);
  const [activeConvId, setActiveConvId] = useState<string | null>(null);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [showEmptyArchives, setShowEmptyArchives] = useState(false);

  const [messages, setMessages] = useState<ChatMessage[]>([]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);
  const [loadingMsgs, setLoadingMsgs] = useState(false);
  const [loadingMore, setLoadingMore] = useState(false);

  const [searchOpen, setSearchOpen] = useState(false);
  const [searchQuery, setSearchQuery] = useState('');
  const [activeSearch, setActiveSearch] = useState('');

  const [draft, setDraft] = useState('');
  const [stagedFiles, setStagedFiles] = useState<StagedFile[]>([]);
  const [replyTo, setReplyTo] = useState<ChatMessage | null>(null);
  const [dragOver, setDragOver] = useState(false);
  const [lightbox, setLightbox] = useState<{ src: string; alt?: string } | null>(null);
  const [showScrollDown, setShowScrollDown] = useState(false);

  const listRef = useRef<HTMLDivElement | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const textareaRef = useRef<HTMLTextAreaElement | null>(null);
  const composingRef = useRef(false);
  const activeConvRef = useRef<string | null>(null);
  const stickToBottomRef = useRef(true);
  const prependingRef = useRef(false);

  useEffect(() => {
    activeConvRef.current = activeConvId;
  }, [activeConvId]);

  const activeConv = useMemo(
    () => conversations.find((c) => c.conversation_id === activeConvId) || null,
    [conversations, activeConvId],
  );

  const loadConversations = useCallback(async () => {
    try {
      const res = await api.conversations();
      const list = res.items || [];
      setConversations(list);
      setActiveConvId((prev) => {
        if (prev && list.some((c) => c.conversation_id === prev)) return prev;
        return list[0]?.conversation_id || null;
      });
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '加载会话列表失败', 'error');
    }
  }, [toast]);

  const scrollToBottom = useCallback((smooth = false) => {
    requestAnimationFrame(() => {
      requestAnimationFrame(() => {
        const el = listRef.current;
        if (!el) return;
        el.scrollTo({ top: el.scrollHeight, behavior: smooth ? 'smooth' : 'auto' });
      });
    });
  }, []);

  const handleListScroll = useCallback(() => {
    const el = listRef.current;
    if (!el) return;
    const dist = el.scrollHeight - el.scrollTop - el.clientHeight;
    stickToBottomRef.current = dist <= 80;
    setShowScrollDown(dist > 220);
  }, []);

  const loadMessages = useCallback(
    async (convId: string, q?: string) => {
      setLoadingMsgs(true);
      stickToBottomRef.current = true;
      setShowScrollDown(false);
      try {
        const page = await api.messages(convId, { limit: 50, q: q || undefined });
        setMessages(page.items || []);
        setNextCursor(page.next_cursor);
        setHasMore(Boolean(page.has_more));
        scrollToBottom(false);
      } catch (err) {
        toast.push(err instanceof ApiError ? err.message : '加载消息失败', 'error');
      } finally {
        setLoadingMsgs(false);
      }
    },
    [scrollToBottom, toast],
  );

  const loadOlder = async () => {
    if (!activeConvId || !nextCursor || loadingMore) return;
    const el = listRef.current;
    const prevHeight = el?.scrollHeight || 0;
    prependingRef.current = true;
    setLoadingMore(true);
    try {
      const page = await api.messages(activeConvId, {
        before: nextCursor,
        limit: 50,
        q: activeSearch || undefined,
      });
      setMessages((prev) => {
        const ids = new Set(prev.map((m) => m.message_id));
        const older = (page.items || []).filter((m) => !ids.has(m.message_id));
        return [...older, ...prev];
      });
      setNextCursor(page.next_cursor);
      setHasMore(Boolean(page.has_more));
      requestAnimationFrame(() => {
        if (el) {
          el.scrollTop = el.scrollHeight - prevHeight;
        }
        prependingRef.current = false;
      });
    } catch (err) {
      prependingRef.current = false;
      toast.push(err instanceof ApiError ? err.message : '加载更早消息失败', 'error');
    } finally {
      setLoadingMore(false);
    }
  };

  useEffect(() => {
    loadConversations();
  }, [loadConversations]);

  useEffect(() => {
    if (!activeConvId) return;
    setReplyTo(null);
    loadMessages(activeConvId, activeSearch);
  }, [activeConvId, activeSearch, loadMessages]);

  // WebSocket 实时消息与投递状态更新
  useEffect(() => {
    const offEvent = mioSocket.onEvent((env) => {
      if (env.event === 'message.created') {
        const convId = String(env.data.conversation_id || '');
        const msg = env.data.message as ChatMessage | undefined;
        if (!msg) return;

        setConversations((prev) =>
          prev.map((c) =>
            c.conversation_id === convId
              ? {
                  ...c,
                  last_message_preview: msg.content_text || (msg.attachments?.length ? '[附件]' : ''),
                  last_message_at: msg.created_at,
                }
              : c,
          ),
        );

        if (convId === activeConvRef.current) {
          setMessages((prev) => {
            // 替换相同 client_msg_id 的本地乐观消息，或去重 message_id
            const idx = prev.findIndex(
              (m) =>
                m.message_id === msg.message_id ||
                (msg.client_msg_id && m.client_msg_id === msg.client_msg_id),
            );
            if (idx >= 0) {
              const next = [...prev];
              next[idx] = msg;
              return next;
            }
            return [...prev, msg];
          });
        }
      } else if (env.event === 'message.updated') {
        const convId = String(env.data.conversation_id || '');
        const msgId = String(env.data.message_id || '');
        if (convId === activeConvRef.current && msgId) {
          setMessages((prev) =>
            prev.map((m) =>
              m.message_id === msgId
                ? {
                    ...m,
                    status: (env.data.status as string) || m.status,
                    deliveries: (env.data.deliveries as DeliveryItem[]) || m.deliveries,
                  }
                : m,
            ),
          );
        }
      } else if (env.event === 'delivery.updated') {
        const msgId = String(env.data.message_id || '');
        const delivery = env.data as unknown as DeliveryItem;
        if (!msgId || !delivery.delivery_id) return;
        setMessages((prev) =>
          prev.map((m) => {
            if (m.message_id !== msgId) return m;
            const existing = m.deliveries || [];
            const idx = existing.findIndex((d) => d.delivery_id === delivery.delivery_id);
            const nextDeliveries =
              idx >= 0
                ? existing.map((d, i) => (i === idx ? { ...d, ...delivery } : d))
                : [...existing, delivery];
            return { ...m, deliveries: nextDeliveries };
          }),
        );
      }
    });

    const offReconnect = mioSocket.onReconnect(() => {
      loadConversations();
      if (activeConvRef.current) {
        loadMessages(activeConvRef.current, activeSearch);
      }
    });

    return () => {
      offEvent();
      offReconnect();
    };
  }, [activeSearch, loadConversations, loadMessages, scrollToBottom]);

  // 清理本地缩略图 URL
  useEffect(() => {
    return () => {
      for (const sf of stagedFiles) {
        if (sf.previewUrl) URL.revokeObjectURL(sf.previewUrl);
      }
    };
  }, []);

  const addFiles = useCallback(
    (incoming: FileList | File[]) => {
      const list = Array.from(incoming);
      if (list.length === 0) return;

      setStagedFiles((prev) => {
        const combinedCount = prev.length + list.length;
        if (combinedCount > MAX_FILES) {
          toast.push(`单次最多上传 ${MAX_FILES} 个附件`, 'warning');
          return prev;
        }
        const currentBytes = prev.reduce((s, x) => s + x.file.size, 0);
        const addBytes = list.reduce((s, f) => s + f.size, 0);
        if (currentBytes + addBytes > MAX_TOTAL_BYTES) {
          toast.push('附件总大小不能超过 20 MiB', 'warning');
          return prev;
        }
        const nextItems: StagedFile[] = list.map((file) => ({
          id: uuid(),
          file,
          previewUrl: file.type.startsWith('image/') ? URL.createObjectURL(file) : null,
        }));
        return [...prev, ...nextItems];
      });
    },
    [toast],
  );

  const removeStagedFile = (id: string) => {
    setStagedFiles((prev) => {
      const target = prev.find((f) => f.id === id);
      if (target?.previewUrl) URL.revokeObjectURL(target.previewUrl);
      return prev.filter((f) => f.id !== id);
    });
  };

  const executeSend = async (
    convId: string,
    clientMsgId: string,
    text: string,
    replyId: string | null,
    files: File[],
  ) => {
    const optimistic: ChatMessage = {
      message_id: `local:${clientMsgId}`,
      conversation_id: convId,
      client_msg_id: clientMsgId,
      sender_kind: 'person',
      sender_person_id: me.person_id,
      sender_display_name: me.display_name || me.username,
      source_channel: 'web',
      content_text: text,
      attachments: [],
      reply_to_message_id: replyId,
      trace_id: null,
      status: 'sending',
      deliveries: [],
      created_at: new Date().toISOString(),
      _retryFiles: files,
    };

    setMessages((prev) => {
      const idx = prev.findIndex((m) => m.client_msg_id === clientMsgId);
      if (idx >= 0) {
        const next = [...prev];
        next[idx] = { ...next[idx], status: 'sending', _localError: undefined };
        return next;
      }
      return [...prev, optimistic];
    });

    try {
      const res = await api.sendMessage(convId, {
        clientMsgId,
        text,
        replyToMessageId: replyId,
        files,
      });
      setMessages((prev) => {
        const idx = prev.findIndex(
          (m) => m.client_msg_id === clientMsgId || m.message_id === res.message.message_id,
        );
        if (idx >= 0) {
          const next = [...prev];
          next[idx] = res.message;
          return next;
        }
        return [...prev, res.message];
      });
    } catch (err) {
      const msg = err instanceof ApiError ? err.message : '发送失败，请重试';
      toast.push(msg, 'error');
      setMessages((prev) =>
        prev.map((m) =>
          m.client_msg_id === clientMsgId
            ? { ...m, status: 'failed', _localError: msg, _retryFiles: files }
            : m,
        ),
      );
    }
  };

  const handleSend = () => {
    if (!activeConv || !activeConv.can_send) return;
    const text = draft.trim();
    if (!text && stagedFiles.length === 0) return;

    const clientMsgId = uuid();
    const files = stagedFiles.map((s) => s.file);
    const replyId = replyTo?.message_id || null;

    // 释放预览
    for (const sf of stagedFiles) {
      if (sf.previewUrl) URL.revokeObjectURL(sf.previewUrl);
    }
    setDraft('');
    setStagedFiles([]);
    setReplyTo(null);
    if (textareaRef.current) {
      textareaRef.current.style.height = 'auto';
    }

    executeSend(activeConv.conversation_id, clientMsgId, text, replyId, files);
  };

  const handleRetry = (msg: ChatMessage) => {
    if (!activeConvId || !msg.client_msg_id) return;
    executeSend(
      activeConvId,
      msg.client_msg_id,
      msg.content_text,
      msg.reply_to_message_id,
      msg._retryFiles || [],
    );
  };

  const handleKeyDown = (e: React.KeyboardEvent<HTMLTextAreaElement>) => {
    if (e.key === 'Enter' && !e.shiftKey && !composingRef.current && !e.nativeEvent.isComposing) {
      e.preventDefault();
      handleSend();
    }
  };

  const handlePaste = (e: React.ClipboardEvent<HTMLTextAreaElement>) => {
    const items = e.clipboardData?.files;
    if (items && items.length > 0) {
      e.preventDefault();
      addFiles(items);
    }
  };

  const messageMap = useMemo(() => {
    const map = new Map<string, ChatMessage>();
    for (const m of messages) map.set(m.message_id, m);
    return map;
  }, [messages]);

  const showMioThinking =
    activeConv &&
    activeConv.can_send &&
    (mioState === 'thinking' || mioState === 'tool_running' || mioState === 'waiting_approval');

  // 消息更新、思考气泡或未发送提示变化时：仅当用户本就在最下端才平滑贴底对齐新消息
  useEffect(() => {
    if (loadingMsgs || prependingRef.current) return;
    if (stickToBottomRef.current) {
      scrollToBottom(true);
    }
  }, [messages, showMioThinking, unsentEvent, loadingMsgs, scrollToBottom]);

  const { primaryConvs, activeArchives, emptyArchives } = useMemo(() => {
    const primary: ConversationItem[] = [];
    const activeArc: ConversationItem[] = [];
    const emptyArc: ConversationItem[] = [];
    for (const c of conversations) {
      if (c.kind === 'owner_unified' || c.can_send) {
        primary.push(c);
      } else if (c.last_message_at || c.last_message_preview) {
        activeArc.push(c);
      } else {
        emptyArc.push(c);
      }
    }
    return { primaryConvs: primary, activeArchives: activeArc, emptyArchives: emptyArc };
  }, [conversations]);

  const formatConvTitle = (conv: ConversationItem) => {
    if (conv.kind === 'group' && /^\d+$/.test(conv.title.trim())) {
      return `${channelLabel(conv.channel_type)} 群 · ${conv.title.trim()}`;
    }
    return conv.title;
  };

  const renderConvItem = (conv: ConversationItem) => {
    const active = conv.conversation_id === activeConvId;
    const isUnified = conv.kind === 'owner_unified';
    const isGroup = conv.kind === 'group';
    return (
      <button
        key={conv.conversation_id}
        type="button"
        onClick={() => {
          setActiveConvId(conv.conversation_id);
          setDrawerOpen(false);
        }}
        className={`group flex w-full cursor-pointer items-start gap-2.5 rounded-2xl p-2.5 text-left transition ${
          active
            ? 'bg-gradient-to-r from-blue-600/12 to-sky-400/10 ring-1 ring-blue-300/70'
            : 'hover:bg-white/80'
        }`}
      >
        {isUnified ? (
          <img
            src="./assets/mio-avatar.jpg"
            alt="御坂澪"
            className="h-9 w-9 shrink-0 rounded-xl object-cover ring-1 ring-blue-200/70"
          />
        ) : (
          <div
            className={`flex h-9 w-9 shrink-0 items-center justify-center rounded-xl ${
              isGroup ? 'bg-indigo-100/80 text-indigo-700' : 'bg-blue-100/80 text-blue-700'
            }`}
          >
            {isGroup ? <Users className="h-4 w-4" /> : <MessageSquare className="h-4 w-4" />}
          </div>
        )}
        <div className="min-w-0 flex-1">
          <div className="flex items-center justify-between gap-1">
            <span className="truncate text-xs font-bold text-blue-950">{formatConvTitle(conv)}</span>
            <span className="shrink-0 text-[10px] text-slate-400 tabular-nums">
              {conv.last_message_at ? formatTime(conv.last_message_at) : ''}
            </span>
          </div>
          <div className="mt-0.5 flex items-center gap-1.5">
            <span className="rounded bg-blue-50 px-1.5 py-0.5 text-[10px] font-medium text-blue-700">
              {channelLabel(conv.channel_type)}
            </span>
            {!conv.can_send && (
              <span className="inline-flex items-center gap-0.5 rounded bg-slate-100 px-1.5 py-0.5 text-[10px] text-slate-500">
                <Lock className="h-2.5 w-2.5" />
                只读
              </span>
            )}
          </div>
          {conv.last_message_preview && (
            <p className="mt-1 truncate text-[11px] text-slate-500">{conv.last_message_preview}</p>
          )}
        </div>
      </button>
    );
  };

  const convSidebar = (
    <div className="flex h-full flex-col bg-white/65 backdrop-blur-xl">
      <div className="flex items-center justify-between border-b border-blue-100/80 px-4 py-3.5">
        <span className="text-xs font-bold tracking-wider text-blue-950/70 uppercase">会话列表</span>
        <span className="rounded-full bg-blue-100/80 px-2 py-0.5 text-[10px] font-semibold text-blue-700 tabular-nums">
          {conversations.length}
        </span>
      </div>
      <div className="flex-1 space-y-1 overflow-y-auto p-2.5">
        {primaryConvs.map(renderConvItem)}

        {activeArchives.length > 0 && (
          <div className="pt-2">
            <div className="mb-1 px-2 text-[10px] font-bold tracking-wider text-slate-400 uppercase">
              其他会话归档 ({activeArchives.length})
            </div>
            <div className="space-y-1">{activeArchives.map(renderConvItem)}</div>
          </div>
        )}

        {emptyArchives.length > 0 && (
          <div className="pt-2">
            <button
              type="button"
              onClick={() => setShowEmptyArchives((v) => !v)}
              className="flex w-full cursor-pointer items-center justify-between rounded-xl px-2.5 py-1.5 text-[11px] font-semibold text-slate-400 transition hover:bg-blue-50/70 hover:text-blue-700"
            >
              <span>暂无消息的归档 ({emptyArchives.length})</span>
              {showEmptyArchives ? (
                <ChevronUp className="h-3.5 w-3.5" />
              ) : (
                <ChevronDown className="h-3.5 w-3.5" />
              )}
            </button>
            {showEmptyArchives && (
              <div className="mt-1 space-y-1 opacity-80">{emptyArchives.map(renderConvItem)}</div>
            )}
          </div>
        )}
      </div>
    </div>
  );

  return (
    <div
      className="relative flex h-full min-h-0 w-full overflow-hidden"
      onDragOver={(e) => {
        if (!activeConv?.can_send) return;
        e.preventDefault();
        setDragOver(true);
      }}
      onDragLeave={(e) => {
        if (e.currentTarget === e.target) setDragOver(false);
      }}
      onDrop={(e) => {
        e.preventDefault();
        setDragOver(false);
        if (!activeConv?.can_send) return;
        if (e.dataTransfer?.files?.length) addFiles(e.dataTransfer.files);
      }}
    >
      {/* 多会话时桌面端展示左侧会话栏 */}
      {conversations.length > 1 && (
        <div className="hidden w-64 shrink-0 border-r border-blue-200/50 lg:block">{convSidebar}</div>
      )}

      {/* 移动端/中屏会话抽屉 */}
      {drawerOpen && (
        <div className="fixed inset-0 z-50 flex lg:hidden">
          <div className="w-72 max-w-[82vw] shadow-2xl">{convSidebar}</div>
          <div className="flex-1 bg-slate-950/30 backdrop-blur-xs" onClick={() => setDrawerOpen(false)} />
        </div>
      )}

      {/* 主对话区域 */}
      <div className="flex min-h-0 min-w-0 flex-1 flex-col">
        {/* 顶部会话信息栏 */}
        <div className="mio-glass flex shrink-0 items-center justify-between gap-2 border-b border-blue-200/50 px-4 py-2.5">
          <div className="flex min-w-0 items-center gap-2.5">
            {conversations.length > 1 && (
              <button
                type="button"
                onClick={() => setDrawerOpen(true)}
                className="cursor-pointer rounded-xl p-2 text-blue-900/70 hover:bg-blue-100/60 lg:hidden"
                aria-label="切换会话"
              >
                <PanelLeft className="h-4 w-4" />
              </button>
            )}
            <div className="min-w-0">
              <div className="flex items-center gap-2">
                <h2 className="truncate text-sm font-bold text-blue-950">
                  {activeConv ? formatConvTitle(activeConv) : '御坂澪'}
                </h2>
                {activeConv && (
                  <span className="rounded-full bg-blue-100/80 px-2 py-0.5 text-[10px] font-semibold text-blue-700">
                    {activeConv.kind === 'owner_unified' ? '统一主线流' : channelLabel(activeConv.channel_type)}
                  </span>
                )}
                {activeConv && !activeConv.can_send && (
                  <span className="inline-flex items-center gap-1 rounded-full bg-slate-100 px-2 py-0.5 text-[10px] font-medium text-slate-600">
                    <Lock className="h-2.5 w-2.5" />
                    只读归档
                  </span>
                )}
              </div>
            </div>
          </div>

          <div className="flex items-center gap-1.5">
            {searchOpen ? (
              <form
                onSubmit={(e) => {
                  e.preventDefault();
                  setActiveSearch(searchQuery.trim());
                }}
                className="flex items-center gap-1 rounded-xl border border-blue-200 bg-white px-2.5 py-1"
              >
                <Search className="h-3.5 w-3.5 text-blue-400" />
                <input
                  type="text"
                  autoFocus
                  value={searchQuery}
                  onChange={(e) => setSearchQuery(e.target.value)}
                  placeholder="搜索历史消息..."
                  className="w-32 bg-transparent text-xs text-blue-950 outline-none sm:w-44"
                />
                <button
                  type="button"
                  onClick={() => {
                    setSearchOpen(false);
                    setSearchQuery('');
                    setActiveSearch('');
                  }}
                  className="text-slate-400 hover:text-slate-600"
                >
                  <X className="h-3.5 w-3.5" />
                </button>
              </form>
            ) : (
              <button
                type="button"
                onClick={() => setSearchOpen(true)}
                className="cursor-pointer rounded-xl p-2 text-blue-900/65 transition hover:bg-white/80 hover:text-blue-700"
                title="搜索消息"
              >
                <Search className="h-4 w-4" />
              </button>
            )}
          </div>
        </div>

        {/* 消息流容器 */}
        <div
          ref={listRef}
          onScroll={handleListScroll}
          className="relative min-h-0 flex-1 overflow-y-auto overflow-x-hidden px-3 py-4 sm:px-6"
        >
          <div className="mx-auto flex max-w-3xl flex-col gap-3.5">
            {hasMore && (
              <div className="flex justify-center pb-1">
                <button
                  type="button"
                  disabled={loadingMore}
                  onClick={loadOlder}
                  className="inline-flex cursor-pointer items-center gap-1.5 rounded-full bg-white/85 px-3.5 py-1.5 text-xs font-medium text-blue-700 shadow-xs ring-1 ring-blue-200/70 transition hover:bg-blue-50 disabled:opacity-50"
                >
                  {loadingMore ? (
                    <Loader2 className="h-3.5 w-3.5 animate-spin" />
                  ) : (
                    <ChevronUp className="h-3.5 w-3.5" />
                  )}
                  加载更早的消息
                </button>
              </div>
            )}

            {loadingMsgs ? (
              <div className="flex flex-col items-center justify-center py-20 text-blue-900/50">
                <Loader2 className="h-6 w-6 animate-spin text-blue-500" />
                <span className="mt-2 text-xs">正在潜入对话流...</span>
              </div>
            ) : messages.length === 0 ? (
              <div className="flex flex-col items-center justify-center py-20 text-center">
                <img
                  src="./assets/mio-avatar.jpg"
                  alt="御坂澪"
                  className="h-16 w-16 rounded-3xl object-cover shadow-md ring-2 ring-white"
                />
                <p className="mt-3 text-sm font-bold text-blue-950">
                  {activeSearch ? `没有找到包含「${activeSearch}」的消息` : '海风正轻，随时可以和澪说说话'}
                </p>
                <p className="mt-1 text-xs text-slate-500">支持 Markdown、数学公式、拖拽/粘贴图片与文档</p>
              </div>
            ) : (
              messages.map((msg) => {
                const isSelf = msg.sender_kind === 'person' && msg.sender_person_id === me.person_id;
                const isMio = msg.sender_kind === 'mio';
                const quoted = msg.reply_to_message_id ? messageMap.get(msg.reply_to_message_id) : null;

                return (
                  <div
                    key={msg.message_id}
                    className={`animate-mio-pop group flex items-end gap-2.5 ${
                      isSelf ? 'flex-row-reverse' : 'flex-row'
                    }`}
                  >
                    {/* 头像 */}
                    {!isSelf && (
                      <div className="shrink-0 self-start pt-0.5">
                        {isMio ? (
                          <img
                            src="./assets/mio-avatar.jpg"
                            alt="御坂澪"
                            className="h-8 w-8 rounded-xl object-cover shadow-xs ring-2 ring-white"
                          />
                        ) : (
                          <div className="flex h-8 w-8 items-center justify-center rounded-xl bg-indigo-100 text-xs font-bold text-indigo-700 ring-2 ring-white">
                            {(msg.sender_display_name || '?').slice(0, 1).toUpperCase()}
                          </div>
                        )}
                      </div>
                    )}

                    {/* 气泡主体与元信息 */}
                    <div className={`flex max-w-[85%] flex-col sm:max-w-[76%] ${isSelf ? 'items-end' : 'items-start'}`}>
                      {!isSelf && !isMio && msg.sender_display_name && (
                        <span className="mb-1 ml-1 text-[11px] font-semibold text-slate-500">
                          {msg.sender_display_name}
                        </span>
                      )}

                      <div className="relative flex items-center gap-1.5">
                        {/* 气泡本体 */}
                        <div
                          className={`rounded-2xl px-4 py-2.5 shadow-sm ${
                            isSelf
                              ? 'rounded-br-md bg-gradient-to-br from-blue-600 to-blue-500 text-white shadow-blue-600/15'
                              : 'rounded-bl-md border border-blue-200/70 bg-white/95 text-blue-950 shadow-blue-950/5'
                          }`}
                        >
                          {/* 引用消息预览 */}
                          {quoted && (
                            <div
                              className={`mb-2 rounded-xl px-2.5 py-1.5 text-xs ${
                                isSelf
                                  ? 'border-l-2 border-white/60 bg-white/15 text-blue-50'
                                  : 'border-l-2 border-blue-400 bg-blue-50/75 text-blue-900/80'
                              }`}
                            >
                              <div className="text-[10px] font-semibold opacity-80">
                                回复 {quoted.sender_kind === 'mio' ? '御坂澪' : quoted.sender_display_name || '消息'}
                              </div>
                              <div className="line-clamp-2">{quoted.content_text || '[附件]'}</div>
                            </div>
                          )}

                          {/* 文本正文 */}
                          {msg.content_text && (
                            <MarkdownView text={msg.content_text} variant={isSelf ? 'user' : 'mio'} />
                          )}

                          {/* 附件列表 */}
                          {msg.attachments && msg.attachments.length > 0 && (
                            <div className="mt-2 flex flex-wrap gap-2">
                              {msg.attachments.map((att) => {
                                if (att.kind === 'image' && att.blob_available) {
                                  return (
                                    <button
                                      key={att.attachment_id}
                                      type="button"
                                      onClick={() => setLightbox({ src: att.url, alt: att.original_name })}
                                      className="group/img relative cursor-pointer overflow-hidden rounded-xl ring-1 ring-black/10"
                                    >
                                      <img
                                        src={att.url}
                                        alt={att.original_name}
                                        loading="lazy"
                                        className="max-h-56 max-w-[240px] object-cover transition group-hover/img:scale-[1.02]"
                                      />
                                    </button>
                                  );
                                }
                                return (
                                  <div
                                    key={att.attachment_id}
                                    className={`flex items-center gap-2 rounded-xl px-3 py-2 text-xs ${
                                      isSelf
                                        ? 'bg-white/15 text-white'
                                        : 'border border-blue-100 bg-blue-50/60 text-blue-950'
                                    }`}
                                  >
                                    <FileText className="h-4 w-4 shrink-0 opacity-75" />
                                    <div className="min-w-0">
                                      <div className="max-w-[160px] truncate font-medium">{att.original_name}</div>
                                      <div className="text-[10px] opacity-70">
                                        {formatBytes(att.size_bytes)}
                                        {!att.blob_available && ' · 原件已清理'}
                                      </div>
                                    </div>
                                    {att.blob_available && (
                                      <a
                                        href={att.url}
                                        download={att.original_name}
                                        className="rounded-lg p-1 hover:bg-black/10"
                                        title="下载文件"
                                      >
                                        <Download className="h-3.5 w-3.5" />
                                      </a>
                                    )}
                                  </div>
                                );
                              })}
                            </div>
                          )}
                        </div>
                      </div>

                      {/* 底部元信息行：时间 + 来源角标 + 投递回执 + 操作按钮 */}
                      <div
                        className={`mt-1 flex flex-wrap items-center gap-1.5 px-1 text-[10px] text-slate-400 ${
                          isSelf ? 'justify-end' : 'justify-start'
                        }`}
                      >
                        <span className="tabular-nums">{formatTime(msg.created_at)}</span>

                        {msg.source_channel && (
                          <span className="rounded bg-white/80 px-1.5 py-0.5 font-medium text-blue-700/80 ring-1 ring-blue-100">
                            {channelLabel(msg.source_channel)}
                          </span>
                        )}

                        {msg.status === 'sending' && (
                          <span className="inline-flex items-center gap-0.5 text-blue-500">
                            <Loader2 className="h-2.5 w-2.5 animate-spin" />
                            发送中
                          </span>
                        )}

                        {msg.status === 'failed' && (
                          <button
                            type="button"
                            onClick={() => handleRetry(msg)}
                            className="inline-flex cursor-pointer items-center gap-1 rounded-full bg-rose-50 px-2 py-0.5 font-semibold text-rose-600 ring-1 ring-rose-200 hover:bg-rose-100"
                          >
                            <RotateCcw className="h-2.5 w-2.5" />
                            重试发送
                          </button>
                        )}

                        {/* 外部通道投递回执 */}
                        {msg.deliveries?.map((d) => (
                          <span
                            key={d.delivery_id}
                            title={d.error_message || d.meaning || d.status}
                            className={`inline-flex items-center gap-0.5 rounded px-1.5 py-0.5 font-medium ${
                              d.status === 'accepted'
                                ? 'bg-emerald-50 text-emerald-700'
                                : d.status === 'failed'
                                  ? 'bg-rose-50 text-rose-600'
                                  : 'bg-amber-50 text-amber-700'
                            }`}
                          >
                            {d.status === 'accepted' ? (
                              <CheckCheck className="h-2.5 w-2.5" />
                            ) : d.status === 'failed' ? (
                              <AlertTriangle className="h-2.5 w-2.5" />
                            ) : (
                              <Clock className="h-2.5 w-2.5" />
                            )}
                            {channelLabel(d.channel_type)}
                          </span>
                        ))}

                        {/* 引用回复按钮 */}
                        {activeConv?.can_send && msg.status !== 'sending' && (
                          <button
                            type="button"
                            onClick={() => setReplyTo(msg)}
                            className="cursor-pointer rounded p-0.5 text-slate-400 opacity-0 transition hover:bg-blue-50 hover:text-blue-600 group-hover:opacity-100"
                            title="引用回复"
                          >
                            <Reply className="h-3 w-3" />
                          </button>
                        )}

                        {/* Owner 透视 Trace 按钮 */}
                        {isOwner && msg.trace_id && (
                          <button
                            type="button"
                            onClick={() => onInspectTrace(msg.trace_id!)}
                            className="inline-flex cursor-pointer items-center gap-0.5 rounded-full bg-blue-50/90 px-1.5 py-0.5 font-medium text-blue-600 transition hover:bg-blue-100"
                            title="前往透明观测台查看本轮模型输入、记忆与工具调用"
                          >
                            <Eye className="h-3 w-3" />
                            透视
                          </button>
                        )}
                      </div>
                    </div>
                  </div>
                );
              })
            )}

            {/* 澪实时思考/工具状态气泡 */}
            {showMioThinking && (
              <div className="animate-mio-pop flex items-center gap-2.5">
                <img
                  src="./assets/mio-avatar.jpg"
                  alt="御坂澪"
                  className="h-8 w-8 rounded-xl object-cover ring-2 ring-white"
                />
                <div className="inline-flex items-center gap-2 rounded-2xl rounded-bl-md border border-blue-200/80 bg-white/90 px-3.5 py-2 text-xs font-medium text-blue-800 shadow-xs">
                  <Sparkles className="h-3.5 w-3.5 animate-pulse text-blue-500" />
                  <span>{mioDetail || (mioState === 'tool_running' ? '正在使用工具...' : mioState === 'waiting_approval' ? '等待你的审批...' : '澪正在思考...')}</span>
                </div>
              </div>
            )}
          </div>
        </div>

        {/* 回到底部悬浮按钮（向上翻看历史时显示） */}
        {showScrollDown && (
          <div className="pointer-events-none flex justify-center pb-1.5">
            <button
              type="button"
              onClick={() => {
                stickToBottomRef.current = true;
                setShowScrollDown(false);
                scrollToBottom(true);
              }}
              className="pointer-events-auto animate-mio-pop inline-flex cursor-pointer items-center gap-1 rounded-full border border-blue-200 bg-white/95 px-3 py-1 text-[11px] font-semibold text-blue-700 shadow-md backdrop-blur hover:bg-blue-50"
            >
              <ChevronDown className="h-3.5 w-3.5" />
              回到最新消息
            </button>
          </div>
        )}

        {/* Owner 未发送内心独白微胶囊 */}
        {isOwner && unsentEvent && unsentEvent.conversation_id === activeConvId && (
          <div className="mx-auto w-full max-w-3xl shrink-0 px-3 pb-1.5 sm:px-6">
            <div className="animate-mio-pop flex items-start justify-between gap-3 overflow-hidden rounded-2xl border border-indigo-200/80 bg-indigo-50/90 px-3.5 py-2.5 text-xs text-indigo-900 shadow-xs">
              <div className="min-w-0 flex-1 overflow-hidden">
                <div className="font-semibold text-indigo-700">未发出的想法</div>
                <p className="mt-0.5 line-clamp-2 break-words text-[11px] leading-relaxed text-indigo-950/80">
                  {unsentEvent.preview || unsentEvent.text}
                </p>
              </div>
              <div className="flex shrink-0 items-center gap-1.5 pt-0.5">
                {unsentEvent.trace_id && (
                  <button
                    type="button"
                    onClick={() => onInspectTrace(unsentEvent.trace_id)}
                    className="cursor-pointer rounded-lg bg-white px-2.5 py-1 text-[11px] font-semibold text-indigo-700 ring-1 ring-indigo-200 transition hover:bg-indigo-100"
                  >
                    透视
                  </button>
                )}
                <button
                  type="button"
                  onClick={onDismissUnsent}
                  className="cursor-pointer rounded-lg p-1 text-indigo-400 transition hover:bg-indigo-100/70 hover:text-indigo-700"
                  aria-label="关闭提示"
                >
                  <X className="h-3.5 w-3.5" />
                </button>
              </div>
            </div>
          </div>
        )}

        {/* 底部输入区 */}
        <div className="shrink-0 px-3 pb-3 pt-1 sm:px-6 sm:pb-4">
          <div className="mx-auto max-w-3xl">
            {activeConv && !activeConv.can_send ? (
              <div className="flex items-center justify-center gap-2 rounded-2xl border border-blue-100 bg-white/75 px-4 py-3 text-xs text-slate-500">
                <Lock className="h-3.5 w-3.5" />
                当前会话为只读归档视图，无法在此发送消息
              </div>
            ) : (
              <div className="mio-glass-strong rounded-3xl p-2.5 shadow-lg shadow-blue-950/5 ring-1 ring-blue-200/70 transition focus-within:ring-2 focus-within:ring-blue-400/80">
                {/* 引用条 */}
                {replyTo && (
                  <div className="mb-2 flex items-center justify-between gap-2 rounded-2xl bg-blue-50/80 px-3 py-1.5 text-xs text-blue-900">
                    <div className="min-w-0 truncate">
                      <span className="font-semibold">
                        回复 {replyTo.sender_kind === 'mio' ? '御坂澪' : replyTo.sender_display_name || '消息'}：
                      </span>
                      <span className="ml-1 opacity-75">{replyTo.content_text || '[附件]'}</span>
                    </div>
                    <button
                      type="button"
                      onClick={() => setReplyTo(null)}
                      className="shrink-0 rounded-full p-0.5 text-blue-400 hover:bg-blue-100 hover:text-blue-700"
                    >
                      <X className="h-3.5 w-3.5" />
                    </button>
                  </div>
                )}

                {/* 待发附件预览 */}
                {stagedFiles.length > 0 && (
                  <div className="mb-2 flex flex-wrap gap-2 px-1">
                    {stagedFiles.map((sf) => (
                      <div
                        key={sf.id}
                        className="relative flex items-center gap-2 rounded-xl border border-blue-200/80 bg-blue-50/60 p-1.5 pr-7 text-xs text-blue-950"
                      >
                        {sf.previewUrl ? (
                          <img
                            src={sf.previewUrl}
                            alt={sf.file.name}
                            className="h-9 w-9 rounded-lg object-cover"
                          />
                        ) : (
                          <FileText className="h-5 w-5 text-blue-500" />
                        )}
                        <div className="max-w-[120px]">
                          <div className="truncate font-medium">{sf.file.name}</div>
                          <div className="text-[10px] text-slate-500">{formatBytes(sf.file.size)}</div>
                        </div>
                        <button
                          type="button"
                          onClick={() => removeStagedFile(sf.id)}
                          className="absolute right-1.5 top-1.5 rounded-full bg-white/90 p-0.5 text-slate-400 shadow-xs hover:text-rose-600"
                        >
                          <X className="h-3 w-3" />
                        </button>
                      </div>
                    ))}
                  </div>
                )}

                <div className="flex items-end gap-2">
                  <input
                    ref={fileInputRef}
                    type="file"
                    multiple
                    className="hidden"
                    onChange={(e) => {
                      if (e.target.files) addFiles(e.target.files);
                      e.target.value = '';
                    }}
                  />
                  <button
                    type="button"
                    onClick={() => fileInputRef.current?.click()}
                    className="mb-0.5 flex h-9 w-9 shrink-0 cursor-pointer items-center justify-center rounded-2xl text-blue-600/80 transition hover:bg-blue-50 hover:text-blue-700"
                    title="上传图片或文件（最多 8 个 / 20 MiB）"
                  >
                    <Paperclip className="h-[18px] w-[18px]" />
                  </button>

                  <textarea
                    ref={textareaRef}
                    rows={1}
                    value={draft}
                    onCompositionStart={() => {
                      composingRef.current = true;
                    }}
                    onCompositionEnd={() => {
                      composingRef.current = false;
                    }}
                    onKeyDown={handleKeyDown}
                    onPaste={handlePaste}
                    onChange={(e) => {
                      setDraft(e.target.value);
                      e.target.style.height = 'auto';
                      e.target.style.height = `${Math.min(160, e.target.scrollHeight)}px`;
                    }}
                    placeholder="和御坂澪说点什么…（Enter 发送，Shift+Enter 换行，支持粘贴截图）"
                    className="max-h-40 min-h-[38px] flex-1 resize-none bg-transparent py-2 text-sm text-blue-950 outline-none placeholder:text-slate-400"
                  />

                  <button
                    type="button"
                    disabled={!draft.trim() && stagedFiles.length === 0}
                    onClick={handleSend}
                    className="mb-0.5 flex h-9 w-9 shrink-0 cursor-pointer items-center justify-center rounded-2xl bg-gradient-to-br from-blue-600 to-blue-500 text-white shadow-md shadow-blue-600/25 transition hover:from-blue-700 hover:to-blue-600 active:scale-95 disabled:cursor-not-allowed disabled:opacity-40"
                    title="发送消息"
                  >
                    <Send className="h-4 w-4" />
                  </button>
                </div>
              </div>
            )}
          </div>
        </div>
      </div>

      {/* 拖拽上传覆盖层 */}
      {dragOver && (
        <div className="pointer-events-none absolute inset-3 z-40 flex items-center justify-center rounded-3xl border-2 border-dashed border-blue-400 bg-blue-50/85 backdrop-blur-sm">
          <div className="text-center">
            <Paperclip className="mx-auto h-8 w-8 text-blue-600" />
            <p className="mt-2 text-sm font-bold text-blue-950">松开即可添加附件</p>
            <p className="text-xs text-blue-700/70">最多 8 个文件，总大小不超过 20 MiB</p>
          </div>
        </div>
      )}

      <Lightbox src={lightbox?.src || null} alt={lightbox?.alt} onClose={() => setLightbox(null)} />
    </div>
  );
};
