import React, { useEffect, useState } from 'react';
import { ShieldAlert, Check, X, Clock, Terminal } from 'lucide-react';
import type { ApprovalItem } from '../types/api';
import { formatCountdown } from '../lib/format';

interface ApprovalPopupProps {
  items: ApprovalItem[];
  onResolve: (approvalId: string, decision: 'approve' | 'deny') => Promise<void>;
  onDismiss: (approvalId: string) => void;
  onOpenCenter: () => void;
}

export const ApprovalPopup: React.FC<ApprovalPopupProps> = ({
  items,
  onResolve,
  onDismiss,
  onOpenCenter,
}) => {
  const [nowMs, setNowMs] = useState(() => Date.now());
  const [busyId, setBusyId] = useState<string | null>(null);

  useEffect(() => {
    if (items.length === 0) return;
    const t = window.setInterval(() => setNowMs(Date.now()), 1000);
    return () => window.clearInterval(t);
  }, [items.length]);

  if (items.length === 0) return null;

  const act = async (id: string, decision: 'approve' | 'deny') => {
    setBusyId(id);
    try {
      await onResolve(id, decision);
    } finally {
      setBusyId(null);
    }
  };

  return (
    <div className="pointer-events-none fixed right-4 top-4 z-[85] flex w-[calc(100vw-2rem)] max-w-md flex-col gap-3">
      {items.slice(0, 3).map((item) => {
        const cd = formatCountdown(item.expires_at, nowMs);
        const isBusy = busyId === item.approval_id;
        return (
          <div
            key={item.approval_id}
            className="pointer-events-auto animate-mio-pop overflow-hidden rounded-2xl border border-rose-200/90 bg-white/95 shadow-2xl shadow-rose-900/15 backdrop-blur-xl"
          >
            <div className="flex items-center justify-between bg-gradient-to-r from-rose-500 to-amber-500 px-4 py-2.5 text-white">
              <div className="flex items-center gap-2 text-xs font-bold tracking-wide">
                <ShieldAlert className="h-4 w-4" />
                <span>需要你的高权工具审批</span>
              </div>
              <div className="flex items-center gap-2">
                <span className="inline-flex items-center gap-1 rounded-full bg-black/20 px-2 py-0.5 font-mono text-[11px] tabular-nums">
                  <Clock className="h-3 w-3" />
                  {cd.label}
                </span>
                <button
                  type="button"
                  onClick={() => onDismiss(item.approval_id)}
                  className="rounded-full p-0.5 hover:bg-white/20"
                  title="暂隐藏（可在审批中心处理）"
                >
                  <X className="h-3.5 w-3.5" />
                </button>
              </div>
            </div>

            <div className="p-4">
              <div className="flex items-center justify-between gap-2">
                <div className="inline-flex items-center gap-1.5 rounded-lg bg-blue-50 px-2.5 py-1 font-mono text-xs font-bold text-blue-900">
                  <Terminal className="h-3.5 w-3.5 text-blue-600" />
                  {item.tool_name}
                </div>
                <span className="text-[11px] font-medium text-slate-500">{item.scope_summary}</span>
              </div>

              {item.reason && (
                <p className="mt-2.5 text-sm font-medium text-blue-950">{item.reason}</p>
              )}

              <pre className="mt-2.5 max-h-32 overflow-auto rounded-xl bg-slate-900 p-2.5 font-mono text-[11px] leading-relaxed text-sky-100">
                {JSON.stringify(item.arguments, null, 2)}
              </pre>

              <div className="mt-3.5 flex items-center gap-2">
                <button
                  type="button"
                  disabled={isBusy || cd.expired}
                  onClick={() => act(item.approval_id, 'approve')}
                  className="flex flex-1 cursor-pointer items-center justify-center gap-1.5 rounded-xl bg-emerald-600 px-3 py-2 text-xs font-semibold text-white shadow-sm transition hover:bg-emerald-700 disabled:opacity-50"
                >
                  <Check className="h-3.5 w-3.5" />
                  允许执行
                </button>
                <button
                  type="button"
                  disabled={isBusy || cd.expired}
                  onClick={() => act(item.approval_id, 'deny')}
                  className="flex flex-1 cursor-pointer items-center justify-center gap-1.5 rounded-xl bg-rose-50 px-3 py-2 text-xs font-semibold text-rose-700 ring-1 ring-rose-200 transition hover:bg-rose-100 disabled:opacity-50"
                >
                  <X className="h-3.5 w-3.5" />
                  拒绝
                </button>
                <button
                  type="button"
                  onClick={onOpenCenter}
                  className="cursor-pointer rounded-xl px-2.5 py-2 text-xs font-medium text-blue-700 hover:bg-blue-50"
                >
                  审批中心
                </button>
              </div>
            </div>
          </div>
        );
      })}
    </div>
  );
};
