import React, { useCallback, useEffect, useState } from 'react';
import {
  ShieldCheck,
  ShieldAlert,
  Zap,
  OctagonX,
  Check,
  X,
  Clock,
  RefreshCw,
  Terminal,
  Loader2,
} from 'lucide-react';
import { api, ApiError } from '../lib/api';
import { formatCountdown, formatFullDateTime } from '../lib/format';
import { useToast } from '../components/Toast';
import type { ActiveAutoApprovalSummary, ApprovalItem } from '../types/api';

interface ApprovalsViewProps {
  autoWindow: ActiveAutoApprovalSummary | null;
  onAutoWindowChanged: (win: ActiveAutoApprovalSummary | null) => void;
  onResolved: (id: string) => void;
}

const STATUS_BADGES: Record<string, { label: string; cls: string }> = {
  pending: { label: '待审批', cls: 'bg-rose-50 text-rose-700 ring-rose-200' },
  approved: { label: '已批准', cls: 'bg-emerald-50 text-emerald-700 ring-emerald-200' },
  auto_approved: { label: '自动批准', cls: 'bg-amber-50 text-amber-700 ring-amber-200' },
  denied: { label: '已拒绝', cls: 'bg-slate-100 text-slate-600 ring-slate-200' },
  expired: { label: '已过期', cls: 'bg-slate-100 text-slate-400 ring-slate-200' },
};

export const ApprovalsView: React.FC<ApprovalsViewProps> = ({
  autoWindow,
  onAutoWindowChanged,
  onResolved,
}) => {
  const toast = useToast();
  const [items, setItems] = useState<ApprovalItem[]>([]);
  const [filter, setFilter] = useState<string>('');
  const [loading, setLoading] = useState(false);
  const [nowMs, setNowMs] = useState(() => Date.now());

  const [duration, setDuration] = useState(30);
  const [reason, setReason] = useState('');
  const [openingWindow, setOpeningWindow] = useState(false);
  const [revokingWindow, setRevokingWindow] = useState(false);
  const [busyId, setBusyId] = useState<string | null>(null);

  useEffect(() => {
    const t = window.setInterval(() => setNowMs(Date.now()), 1000);
    return () => window.clearInterval(t);
  }, []);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const res = await api.approvals({ status: filter || undefined, limit: 80 });
      setItems(res.items || []);
      onAutoWindowChanged(res.active_auto_window || null);
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '加载审批列表失败', 'error');
    } finally {
      setLoading(false);
    }
  }, [filter, onAutoWindowChanged, toast]);

  useEffect(() => {
    load();
  }, [load]);

  const handleResolve = async (id: string, decision: 'approve' | 'deny') => {
    setBusyId(id);
    try {
      const updated = await api.resolveApproval(id, decision);
      setItems((prev) => prev.map((x) => (x.approval_id === id ? updated : x)));
      onResolved(id);
      toast.push(decision === 'approve' ? '已批准该工具调用' : '已拒绝该工具调用', 'success');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '审批操作失败', 'error');
    } finally {
      setBusyId(null);
    }
  };

  const handleOpenWindow = async () => {
    if (!reason.trim()) {
      toast.push('请填写开启限时自动批准的理由', 'warning');
      return;
    }
    const ok = window.confirm(
      `确认开启「${duration} 分钟」全工具自动批准窗口（all_tools）？\n\n期间领地外高权工具调用将自动放行，你随时可以一键急停撤销。`,
    );
    if (!ok) return;

    setOpeningWindow(true);
    try {
      const created = await api.openAutoWindow(duration, 'all_tools', reason.trim());
      onAutoWindowChanged(created);
      setReason('');
      toast.push(`已开启 ${duration} 分钟自动批准窗口`, 'success');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '开启失败', 'error');
    } finally {
      setOpeningWindow(false);
    }
  };

  const handleRevoke = async () => {
    setRevokingWindow(true);
    try {
      await api.revokeAutoWindow();
      onAutoWindowChanged(null);
      toast.push('已急停撤销自动批准窗口', 'info');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '撤销失败', 'error');
    } finally {
      setRevokingWindow(false);
    }
  };

  const autoCd = autoWindow ? formatCountdown(autoWindow.expires_at, nowMs) : null;
  const activeAuto = Boolean(autoWindow && autoCd && !autoCd.expired);

  return (
    <div className="flex h-full min-h-0 flex-col gap-4 overflow-y-auto p-3 sm:p-5">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div>
          <h1 className="text-lg font-bold tracking-tight text-blue-950">权限审批中心</h1>
          <p className="text-xs text-slate-500">所有领地外高权工具调用仅允许在 WebUI 内审批，绝不接受外部通道越权审批</p>
        </div>
        <button
          type="button"
          onClick={load}
          className="inline-flex cursor-pointer items-center gap-1.5 rounded-xl bg-white px-3 py-1.5 text-xs font-semibold text-blue-700 shadow-xs ring-1 ring-blue-200 hover:bg-blue-50"
        >
          <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} />
          刷新
        </button>
      </div>

      {/* 限时自动批准指挥卡 */}
      <div
        className={`mio-card overflow-hidden rounded-3xl p-5 ${
          activeAuto ? 'border-amber-300 bg-gradient-to-br from-amber-50/90 to-white' : ''
        }`}
      >
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div className="flex items-start gap-3">
            <div
              className={`flex h-11 w-11 shrink-0 items-center justify-center rounded-2xl ${
                activeAuto ? 'bg-amber-500 text-white shadow-md shadow-amber-500/25' : 'bg-blue-50 text-blue-600'
              }`}
            >
              <Zap className="h-5 w-5" />
            </div>
            <div>
              <h2 className="text-sm font-bold text-blue-950">限时自动批准窗口</h2>
              <p className="mt-0.5 text-xs text-slate-500">
                离开电脑或集中排查任务时，可授权御坂澪在指定时间内自动放行高权工具调用
              </p>
            </div>
          </div>

          {activeAuto && autoCd && (
            <div className="flex items-center gap-3">
              <div className="text-right">
                <div className="text-[10px] font-semibold uppercase tracking-wider text-amber-700">剩余时间</div>
                <div className="font-mono text-2xl font-bold tabular-nums text-amber-800">{autoCd.label}</div>
              </div>
              <button
                type="button"
                disabled={revokingWindow}
                onClick={handleRevoke}
                className="inline-flex cursor-pointer items-center gap-1.5 rounded-2xl bg-rose-600 px-4 py-2.5 text-xs font-bold text-white shadow-md shadow-rose-600/25 transition hover:bg-rose-700 disabled:opacity-50"
              >
                <OctagonX className="h-4 w-4" />
                一键急停撤销
              </button>
            </div>
          )}
        </div>

        {activeAuto && autoWindow ? (
          <div className="mt-3 flex flex-wrap items-center gap-3 rounded-2xl bg-white/80 px-3.5 py-2.5 text-xs text-amber-950 ring-1 ring-amber-200/80">
            <span className="rounded-lg bg-amber-100 px-2 py-0.5 font-mono font-semibold text-amber-800">
              {autoWindow.scope}
            </span>
            {autoWindow.reason && <span>理由：{autoWindow.reason}</span>}
            <span className="text-slate-400">截止：{formatFullDateTime(autoWindow.expires_at)}</span>
          </div>
        ) : (
          <div className="mt-4 flex flex-wrap items-center gap-2.5">
            <div className="flex items-center gap-1 rounded-xl bg-blue-50/80 p-1">
              {[15, 30, 60, 120].map((m) => (
                <button
                  key={m}
                  type="button"
                  onClick={() => setDuration(m)}
                  className={`cursor-pointer rounded-lg px-2.5 py-1 text-xs font-semibold tabular-nums transition ${
                    duration === m ? 'bg-white text-blue-700 shadow-xs' : 'text-slate-500 hover:text-blue-900'
                  }`}
                >
                  {m} 分钟
                </button>
              ))}
            </div>
            <input
              type="text"
              value={reason}
              onChange={(e) => setReason(e.target.value)}
              placeholder="输入授权理由（如：今晚离开 30 分钟自动排查任务）"
              className="min-w-[220px] flex-1 rounded-xl border border-blue-200 bg-white px-3 py-2 text-xs text-blue-950 outline-none focus:border-blue-400"
            />
            <button
              type="button"
              disabled={openingWindow}
              onClick={handleOpenWindow}
              className="inline-flex cursor-pointer items-center gap-1.5 rounded-xl bg-gradient-to-r from-amber-500 to-orange-500 px-4 py-2 text-xs font-semibold text-white shadow-sm transition hover:from-amber-600 hover:to-orange-600 disabled:opacity-50"
            >
              {openingWindow ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <ShieldAlert className="h-3.5 w-3.5" />}
              开启自动批准 (all_tools)
            </button>
          </div>
        )}
      </div>

      {/* 审批审计列表 */}
      <div className="mio-card flex flex-1 flex-col rounded-3xl p-4 sm:p-5">
        <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
          <div className="flex items-center gap-2 text-xs font-bold text-blue-950">
            <ShieldCheck className="h-4 w-4 text-blue-600" />
            审批记录 ({items.length})
          </div>
          <div className="flex flex-wrap items-center gap-1 rounded-xl bg-blue-50/80 p-1 text-xs">
            {[
              { id: '', label: '全部' },
              { id: 'pending', label: '待审批' },
              { id: 'approved', label: '已批准' },
              { id: 'auto_approved', label: '自动批准' },
              { id: 'denied', label: '已拒绝' },
              { id: 'expired', label: '已过期' },
            ].map((tab) => (
              <button
                key={tab.id}
                type="button"
                onClick={() => setFilter(tab.id)}
                className={`cursor-pointer rounded-lg px-2.5 py-1 text-[11px] font-semibold transition ${
                  filter === tab.id ? 'bg-white text-blue-700 shadow-xs' : 'text-slate-500 hover:text-blue-900'
                }`}
              >
                {tab.label}
              </button>
            ))}
          </div>
        </div>

        {loading && items.length === 0 ? (
          <div className="py-16 text-center text-blue-500">
            <Loader2 className="mx-auto h-6 w-6 animate-spin" />
          </div>
        ) : items.length === 0 ? (
          <div className="py-16 text-center text-xs text-slate-400">暂无符合条件的审批记录</div>
        ) : (
          <div className="space-y-3">
            {items.map((item) => {
              const badge = STATUS_BADGES[item.status] || STATUS_BADGES.expired;
              const isPending = item.status === 'pending';
              const cd = isPending ? formatCountdown(item.expires_at, nowMs) : null;
              const isBusy = busyId === item.approval_id;

              return (
                <div
                  key={item.approval_id}
                  className={`rounded-2xl border p-4 transition ${
                    isPending
                      ? 'border-rose-200 bg-rose-50/30'
                      : 'border-blue-100 bg-white/80'
                  }`}
                >
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="inline-flex items-center gap-1 rounded-lg bg-blue-50 px-2 py-0.5 font-mono text-xs font-bold text-blue-900">
                        <Terminal className="h-3.5 w-3.5 text-blue-600" />
                        {item.tool_name}
                      </span>
                      <span className={`rounded-full px-2 py-0.5 text-[10px] font-semibold ring-1 ${badge.cls}`}>
                        {badge.label}
                      </span>
                      <span className="text-[11px] text-slate-500">{item.scope_summary}</span>
                    </div>

                    <div className="flex items-center gap-2 text-[11px] text-slate-400">
                      {isPending && cd && (
                        <span className="inline-flex items-center gap-1 rounded-full bg-rose-100 px-2 py-0.5 font-mono font-bold text-rose-700 tabular-nums">
                          <Clock className="h-3 w-3" />
                          {cd.label}
                        </span>
                      )}
                      {item.resolved_by_username && <span>处理人：{item.resolved_by_username}</span>}
                      <span>{formatFullDateTime(item.created_at)}</span>
                    </div>
                  </div>

                  {item.reason && <p className="mt-2 text-xs font-medium text-blue-950">{item.reason}</p>}

                  <pre className="mt-2 max-h-40 overflow-auto rounded-xl bg-slate-900 p-2.5 font-mono text-[11px] text-sky-100">
                    {JSON.stringify(item.arguments, null, 2)}
                  </pre>

                  {isPending && (
                    <div className="mt-3 flex items-center gap-2">
                      <button
                        type="button"
                        disabled={isBusy || cd?.expired}
                        onClick={() => handleResolve(item.approval_id, 'approve')}
                        className="inline-flex cursor-pointer items-center gap-1 rounded-xl bg-emerald-600 px-4 py-1.5 text-xs font-semibold text-white hover:bg-emerald-700 disabled:opacity-50"
                      >
                        <Check className="h-3.5 w-3.5" />
                        批准执行
                      </button>
                      <button
                        type="button"
                        disabled={isBusy || cd?.expired}
                        onClick={() => handleResolve(item.approval_id, 'deny')}
                        className="inline-flex cursor-pointer items-center gap-1 rounded-xl bg-rose-50 px-4 py-1.5 text-xs font-semibold text-rose-700 ring-1 ring-rose-200 hover:bg-rose-100 disabled:opacity-50"
                      >
                        <X className="h-3.5 w-3.5" />
                        拒绝
                      </button>
                    </div>
                  )}
                </div>
              );
            })}
          </div>
        )}
      </div>
    </div>
  );
};
