import React, { useCallback, useEffect, useState } from 'react';
import {
  Activity,
  Brain,
  Wrench,
  ChevronRight,
  RefreshCw,
  Loader2,
  AlertCircle,
  Clock,
  FileCode2,
  MessageSquareDashed,
  CheckCircle2,
  X,
} from 'lucide-react';
import { api, ApiError } from '../../lib/api';
import { formatFullDateTime, formatTime } from '../../lib/format';
import { useToast } from '../../components/Toast';
import type { ToolCatalogItem, TraceDetail, TraceSummary } from '../../types/api';

interface TracesTabProps {
  focusTraceId: string | null;
  onClearFocus: () => void;
}

const TRIGGER_LABELS: Record<string, string> = {
  user_message: '对话消息',
  chat: '对话消息',
  initiative: '自主思考',
  reminder: '定时提醒',
  consolidation: '记忆整理',
};

const TIER_STYLES: Record<string, string> = {
  vivid: 'bg-emerald-50 text-emerald-700 ring-emerald-200',
  hazy: 'bg-blue-50 text-blue-700 ring-blue-200',
  faint: 'bg-amber-50 text-amber-700 ring-amber-200',
  faded: 'bg-slate-100 text-slate-500 ring-slate-200',
};

export const TracesTab: React.FC<TracesTabProps> = ({ focusTraceId, onClearFocus }) => {
  const toast = useToast();
  const [traces, setTraces] = useState<TraceSummary[]>([]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);
  const [loading, setLoading] = useState(false);

  const [selectedId, setSelectedId] = useState<string | null>(focusTraceId);
  const [detail, setDetail] = useState<TraceDetail | null>(null);
  const [loadingDetail, setLoadingDetail] = useState(false);
  const [showToolsModal, setShowToolsModal] = useState(false);
  const [tools, setTools] = useState<ToolCatalogItem[]>([]);
  const [loadingTools, setLoadingTools] = useState(false);

  const loadTraces = useCallback(
    async (cursor?: string) => {
      setLoading(true);
      try {
        const res = await api.traces({ limit: 30, before: cursor });
        if (cursor) {
          setTraces((prev) => [...prev, ...(res.items || [])]);
        } else {
          setTraces(res.items || []);
          setSelectedId((prev) => prev || focusTraceId || res.items?.[0]?.trace_id || null);
        }
        setNextCursor(res.next_cursor);
        setHasMore(Boolean(res.has_more));
      } catch (err) {
        toast.push(err instanceof ApiError ? err.message : '加载回合列表失败', 'error');
      } finally {
        setLoading(false);
      }
    },
    [focusTraceId, toast],
  );

  useEffect(() => {
    loadTraces();
  }, [loadTraces]);

  useEffect(() => {
    if (focusTraceId) {
      setSelectedId(focusTraceId);
    }
  }, [focusTraceId]);

  useEffect(() => {
    if (!selectedId) {
      setDetail(null);
      return;
    }
    let cancelled = false;
    setLoadingDetail(true);
    api
      .traceDetail(selectedId)
      .then((d) => {
        if (!cancelled) setDetail(d);
      })
      .catch((err) => {
        if (!cancelled) toast.push(err instanceof ApiError ? err.message : '加载回合详情失败', 'error');
      })
      .finally(() => {
        if (!cancelled) setLoadingDetail(false);
      });
    return () => {
      cancelled = true;
    };
  }, [selectedId, toast]);

  const openToolsCatalog = async () => {
    setShowToolsModal(true);
    if (tools.length > 0) return;
    setLoadingTools(true);
    try {
      const res = await api.tools();
      setTools(res.items || []);
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '加载工具目录失败', 'error');
    } finally {
      setLoadingTools(false);
    }
  };

  return (
    <div className="flex h-full min-h-0 flex-col gap-3 md:flex-row">
      {/* 左侧回合时间轴 */}
      <div className="mio-card flex min-h-0 w-full flex-col overflow-hidden rounded-2xl md:w-80 md:shrink-0">
        <div className="flex items-center justify-between border-b border-blue-100 px-3.5 py-2.5">
          <span className="text-xs font-bold text-blue-950">最近回合 ({traces.length})</span>
          <div className="flex items-center gap-1">
            <button
              type="button"
              onClick={openToolsCatalog}
              className="inline-flex cursor-pointer items-center gap-1 rounded-lg bg-blue-50 px-2 py-1 text-[11px] font-semibold text-blue-700 hover:bg-blue-100"
            >
              <Wrench className="h-3 w-3" />
              工具目录
            </button>
            <button
              type="button"
              onClick={() => loadTraces()}
              className="cursor-pointer rounded-lg p-1 text-slate-400 hover:bg-blue-50 hover:text-blue-600"
              title="刷新"
            >
              <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} />
            </button>
          </div>
        </div>

        <div className="min-h-0 flex-1 divide-y divide-blue-50 overflow-y-auto">
          {traces.map((t) => {
            const active = t.trace_id === selectedId;
            const durationMs =
              t.completed_at && t.started_at
                ? Math.max(0, new Date(t.completed_at).getTime() - new Date(t.started_at).getTime())
                : null;
            return (
              <button
                key={t.trace_id}
                type="button"
                onClick={() => {
                  setSelectedId(t.trace_id);
                  if (focusTraceId) onClearFocus();
                }}
                className={`flex w-full cursor-pointer flex-col gap-1.5 px-3.5 py-3 text-left transition ${
                  active ? 'bg-blue-50/90' : 'hover:bg-blue-50/40'
                }`}
              >
                <div className="flex items-center justify-between gap-2">
                  <span className="inline-flex items-center gap-1.5 text-xs font-bold text-blue-950">
                    <Activity className={`h-3.5 w-3.5 ${t.error_message ? 'text-rose-500' : 'text-blue-500'}`} />
                    {TRIGGER_LABELS[t.trigger_kind] || t.trigger_kind}
                  </span>
                  <span className="font-mono text-[10px] text-slate-400 tabular-nums">
                    {formatTime(t.started_at, true)}
                  </span>
                </div>

                <div className="flex flex-wrap items-center gap-1.5 text-[10px]">
                  <span className="rounded bg-white px-1.5 py-0.5 font-mono text-slate-600 ring-1 ring-blue-100">
                    {t.engine_name}
                  </span>
                  {durationMs !== null && (
                    <span className="text-slate-400 tabular-nums">{(durationMs / 1000).toFixed(1)}s</span>
                  )}
                  <span className="inline-flex items-center gap-0.5 rounded bg-emerald-50 px-1.5 py-0.5 text-emerald-700">
                    <Brain className="h-2.5 w-2.5" />
                    {t.injected_memory_count || 0}
                  </span>
                  <span className="inline-flex items-center gap-0.5 rounded bg-indigo-50 px-1.5 py-0.5 text-indigo-700">
                    <Wrench className="h-2.5 w-2.5" />
                    {t.tool_call_count || 0}
                  </span>
                  {Boolean(t.has_unsent_text) && (
                    <span className="rounded bg-violet-50 px-1.5 py-0.5 text-violet-700">含未发草稿</span>
                  )}
                </div>

                {t.error_message && (
                  <div className="truncate text-[11px] font-medium text-rose-600">{t.error_message}</div>
                )}
              </button>
            );
          })}

          {hasMore && (
            <div className="p-3 text-center">
              <button
                type="button"
                disabled={loading}
                onClick={() => nextCursor && loadTraces(nextCursor)}
                className="cursor-pointer text-xs font-semibold text-blue-600 hover:underline"
              >
                加载更多回合
              </button>
            </div>
          )}

          {!loading && traces.length === 0 && (
            <div className="py-16 text-center text-xs text-slate-400">暂无回合记录</div>
          )}
        </div>
      </div>

      {/* 右侧完整透视面板 */}
      <div className="mio-card min-h-0 flex-1 overflow-y-auto rounded-2xl p-4 sm:p-5">
        {loadingDetail ? (
          <div className="flex h-full items-center justify-center text-blue-500">
            <Loader2 className="h-6 w-6 animate-spin" />
          </div>
        ) : !detail ? (
          <div className="flex h-full flex-col items-center justify-center text-center text-slate-400">
            <Activity className="h-8 w-8 opacity-40" />
            <p className="mt-2 text-xs">在左侧选择一个回合，查看送进模型的完整输入、记忆与工具回执</p>
          </div>
        ) : (
          <div className="space-y-5">
            {/* 头部概要 */}
            <div className="flex flex-wrap items-start justify-between gap-3 border-b border-blue-100 pb-4">
              <div>
                <div className="flex flex-wrap items-center gap-2">
                  <h3 className="text-base font-bold text-blue-950">
                    {TRIGGER_LABELS[detail.trigger_kind] || detail.trigger_kind}
                  </h3>
                  <span className="rounded-lg bg-blue-50 px-2 py-0.5 font-mono text-xs font-semibold text-blue-700">
                    {detail.engine_name}
                  </span>
                  {detail.stop_reason && (
                    <span className="rounded-lg bg-emerald-50 px-2 py-0.5 font-mono text-xs text-emerald-700">
                      {detail.stop_reason}
                    </span>
                  )}
                </div>
                <div className="mt-1.5 flex flex-wrap items-center gap-3 text-[11px] text-slate-500">
                  <span className="font-mono">ID: {detail.trace_id}</span>
                  <span className="inline-flex items-center gap-1">
                    <Clock className="h-3 w-3" />
                    {formatFullDateTime(detail.started_at)}
                  </span>
                  <span>会话: {detail.conversation_id}</span>
                  <span>隔离域: {detail.isolation_scope_id}</span>
                </div>
              </div>
            </div>

            {detail.error_message && (
              <div className="flex items-start gap-2 rounded-xl border border-rose-200 bg-rose-50 p-3 text-xs text-rose-800">
                <AlertCircle className="mt-0.5 h-4 w-4 shrink-0 text-rose-500" />
                <div>
                  <div className="font-bold">执行异常</div>
                  <div className="mt-0.5">{detail.error_message}</div>
                </div>
              </div>
            )}

            {/* 未发送内心独白 */}
            {detail.unsent_text && (
              <div className="rounded-2xl border border-violet-200 bg-violet-50/70 p-3.5">
                <div className="flex items-center gap-1.5 text-xs font-bold text-violet-900">
                  <MessageSquareDashed className="h-4 w-4 text-violet-600" />
                  未发出的文本 / 内心独白
                </div>
                <pre className="mt-2 whitespace-pre-wrap font-sans text-xs leading-relaxed text-violet-950/90">
                  {detail.unsent_text}
                </pre>
              </div>
            )}

            {/* 注入的记忆 */}
            <section>
              <h4 className="mb-2.5 flex items-center gap-1.5 text-xs font-bold text-blue-950">
                <Brain className="h-4 w-4 text-emerald-600" />
                注入记忆 ({detail.injected_memories?.length || 0})
              </h4>
              {detail.injected_memories && detail.injected_memories.length > 0 ? (
                <div className="grid gap-2.5 sm:grid-cols-2">
                  {detail.injected_memories.map((mem, idx) => (
                    <div
                      key={`${mem.id}-${idx}`}
                      className="rounded-xl border border-blue-100 bg-blue-50/35 p-3 text-xs"
                    >
                      <div className="flex items-center justify-between gap-2">
                        <span className="font-bold text-blue-950">
                          [{mem.layer}] {mem.title || mem.subject || mem.id}
                        </span>
                        {mem.rendered_tier && (
                          <span
                            className={`rounded-full px-2 py-0.5 text-[10px] font-semibold ring-1 ${
                              TIER_STYLES[mem.rendered_tier] || TIER_STYLES.faded
                            }`}
                          >
                            {mem.rendered_tier}
                            {typeof mem.clarity === 'number' ? ` · ${Math.round(mem.clarity * 100)}%` : ''}
                          </span>
                        )}
                      </div>
                      <p className="mt-1.5 leading-relaxed text-slate-700">{mem.rendered_text}</p>
                    </div>
                  ))}
                </div>
              ) : (
                <p className="text-xs text-slate-400">本轮未注入额外 L2/L3 记忆</p>
              )}
            </section>

            {/* 工具调用瀑布 */}
            <section>
              <h4 className="mb-2.5 flex items-center gap-1.5 text-xs font-bold text-blue-950">
                <Wrench className="h-4 w-4 text-indigo-600" />
                工具调用记录 ({detail.tool_calls?.length || 0})
              </h4>
              {detail.tool_calls && detail.tool_calls.length > 0 ? (
                <div className="space-y-2.5">
                  {detail.tool_calls.map((tc, i) => (
                    <details
                      key={i}
                      open={i < 3}
                      className="group rounded-xl border border-indigo-100 bg-white p-3"
                    >
                      <summary className="flex cursor-pointer list-none items-center justify-between text-xs font-bold text-blue-950">
                        <span className="flex items-center gap-2">
                          <ChevronRight className="h-3.5 w-3.5 text-indigo-500 transition group-open:rotate-90" />
                          <span className="font-mono text-indigo-700">{tc.tool_name}</span>
                        </span>
                        {tc.duration_ms !== undefined && (
                          <span className="font-mono text-[11px] font-normal text-slate-400 tabular-nums">
                            {tc.duration_ms} ms
                          </span>
                        )}
                      </summary>
                      <div className="mt-2.5 grid gap-2 lg:grid-cols-2">
                        <div>
                          <div className="mb-1 text-[10px] font-semibold uppercase text-slate-400">入参 Arguments</div>
                          <pre className="max-h-48 overflow-auto rounded-lg bg-slate-900 p-2.5 font-mono text-[11px] text-sky-100">
                            {JSON.stringify(tc.arguments, null, 2)}
                          </pre>
                        </div>
                        <div>
                          <div className="mb-1 text-[10px] font-semibold uppercase text-slate-400">回执 Result</div>
                          <pre className="max-h-48 overflow-auto rounded-lg bg-slate-900 p-2.5 font-mono text-[11px] text-emerald-200">
                            {JSON.stringify(tc.result, null, 2)}
                          </pre>
                        </div>
                      </div>
                    </details>
                  ))}
                </div>
              ) : (
                <p className="text-xs text-slate-400">本轮未调用外部工具</p>
              )}
            </section>

            {/* 挂载工具列表 */}
            {detail.mounted_tools && detail.mounted_tools.length > 0 && (
              <section>
                <h4 className="mb-2 text-xs font-bold text-blue-950">
                  本轮挂载工具 ({detail.mounted_tools.length})
                </h4>
                <div className="flex flex-wrap gap-1.5">
                  {detail.mounted_tools.map((name) => (
                    <span
                      key={name}
                      className="rounded-lg bg-blue-50 px-2 py-0.5 font-mono text-[11px] text-blue-800 ring-1 ring-blue-100"
                    >
                      {name}
                    </span>
                  ))}
                </div>
              </section>
            )}

            {/* 完整模型输入 */}
            {detail.model_input && (
              <section>
                <h4 className="mb-2 flex items-center gap-1.5 text-xs font-bold text-blue-950">
                  <FileCode2 className="h-4 w-4 text-blue-600" />
                  送入模型的完整输入 (model_input)
                </h4>
                {detail.model_input.context_header && (
                  <details className="mb-2 rounded-xl border border-blue-100 bg-blue-50/30 p-3">
                    <summary className="cursor-pointer text-xs font-semibold text-blue-900">
                      Context Header（人格版本 v{detail.model_input.persona_version ?? '?'}）
                    </summary>
                    <pre className="mt-2 max-h-72 overflow-auto whitespace-pre-wrap font-mono text-[11px] leading-relaxed text-slate-700">
                      {detail.model_input.context_header}
                    </pre>
                  </details>
                )}
                <details className="rounded-xl border border-blue-100 bg-slate-900 p-3 text-slate-100">
                  <summary className="cursor-pointer text-xs font-semibold text-sky-300">
                    查看完整原始 JSON
                  </summary>
                  <pre className="mt-2 max-h-96 overflow-auto font-mono text-[11px] leading-relaxed text-sky-100">
                    {JSON.stringify(detail.model_input, null, 2)}
                  </pre>
                </details>
              </section>
            )}
          </div>
        )}
      </div>

      {/* 实际工具目录弹窗 */}
      {showToolsModal && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/45 p-4 backdrop-blur-xs"
          onClick={() => setShowToolsModal(false)}
        >
          <div
            className="animate-mio-pop flex max-h-[82vh] w-full max-w-2xl flex-col overflow-hidden rounded-3xl bg-white shadow-2xl"
            onClick={(e) => e.stopPropagation()}
          >
            <div className="flex items-center justify-between border-b border-blue-100 px-5 py-3.5">
              <div className="flex items-center gap-2 text-sm font-bold text-blue-950">
                <Wrench className="h-4 w-4 text-blue-600" />
                当前宿主真实工具目录 ({tools.length})
              </div>
              <button
                type="button"
                onClick={() => setShowToolsModal(false)}
                className="cursor-pointer rounded-full p-1 text-slate-400 hover:bg-slate-100"
              >
                <X className="h-4 w-4" />
              </button>
            </div>
            <div className="flex-1 space-y-2.5 overflow-y-auto p-5">
              {loadingTools ? (
                <div className="py-12 text-center text-blue-500">
                  <Loader2 className="mx-auto h-6 w-6 animate-spin" />
                </div>
              ) : (
                tools.map((tool) => (
                  <div key={tool.name} className="rounded-2xl border border-blue-100 bg-blue-50/30 p-3.5">
                    <div className="flex items-center justify-between gap-2">
                      <span className="font-mono text-xs font-bold text-blue-950">{tool.name}</span>
                      <div className="flex items-center gap-1.5 text-[10px]">
                        <span className="rounded bg-white px-1.5 py-0.5 text-slate-600 ring-1 ring-blue-100">
                          {tool.provider}
                        </span>
                        <span
                          className={`inline-flex items-center gap-0.5 rounded px-1.5 py-0.5 font-semibold ${
                            tool.enabled ? 'bg-emerald-50 text-emerald-700' : 'bg-slate-100 text-slate-500'
                          }`}
                        >
                          <CheckCircle2 className="h-2.5 w-2.5" />
                          {tool.enabled ? '已启用' : '已停用'}
                        </span>
                      </div>
                    </div>
                    <p className="mt-1 text-xs text-slate-600">{tool.description}</p>
                  </div>
                ))
              )}
            </div>
          </div>
        </div>
      )}
    </div>
  );
};
