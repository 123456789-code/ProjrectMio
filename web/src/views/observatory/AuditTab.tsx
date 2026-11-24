import React, { useCallback, useEffect, useState } from 'react';
import { ScrollText, RefreshCw, Loader2 } from 'lucide-react';
import { api, ApiError } from '../../lib/api';
import { formatFullDateTime } from '../../lib/format';
import { useToast } from '../../components/Toast';
import type { AuditLogItem } from '../../types/api';

export const AuditTab: React.FC = () => {
  const toast = useToast();
  const [items, setItems] = useState<AuditLogItem[]>([]);
  const [loading, setLoading] = useState(false);
  const [actionFilter, setActionFilter] = useState('');

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const res = await api.auditLogs({ action: actionFilter.trim() || undefined, limit: 100 });
      setItems(res.items || []);
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '加载审计日志失败', 'error');
    } finally {
      setLoading(false);
    }
  }, [actionFilter, toast]);

  useEffect(() => {
    load();
  }, [load]);

  return (
    <div className="mio-card flex h-full min-h-0 flex-col overflow-hidden rounded-2xl">
      <div className="flex flex-wrap items-center justify-between gap-2 border-b border-blue-100 px-4 py-3">
        <div className="flex items-center gap-2 text-xs font-bold text-blue-950">
          <ScrollText className="h-4 w-4 text-blue-600" />
          系统审计记录 ({items.length})
        </div>
        <div className="flex items-center gap-2">
          <input
            type="text"
            value={actionFilter}
            onChange={(e) => setActionFilter(e.target.value)}
            placeholder="按 action 精确筛选..."
            className="w-44 rounded-xl border border-blue-200 bg-white px-3 py-1.5 text-xs outline-none focus:border-blue-400"
          />
          <button
            type="button"
            onClick={load}
            className="cursor-pointer rounded-xl bg-blue-50 p-1.5 text-blue-700 hover:bg-blue-100"
            title="刷新"
          >
            <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} />
          </button>
        </div>
      </div>

      <div className="min-h-0 flex-1 overflow-y-auto divide-y divide-blue-50">
        {loading && items.length === 0 ? (
          <div className="py-16 text-center text-blue-500">
            <Loader2 className="mx-auto h-6 w-6 animate-spin" />
          </div>
        ) : items.length === 0 ? (
          <div className="py-16 text-center text-xs text-slate-400">暂无审计日志</div>
        ) : (
          items.map((item, idx) => (
            <div key={item.audit_id || idx} className="flex flex-col gap-1 px-4 py-3 text-xs hover:bg-blue-50/30">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  <span className="rounded bg-blue-50 px-1.5 py-0.5 font-mono text-[11px] font-semibold text-blue-700">
                    {item.action}
                  </span>
                  <span className="font-semibold text-blue-950">
                    {item.actor_username || item.actor_kind || 'system'}
                  </span>
                  {item.actor_role && (
                    <span className="text-[10px] text-slate-400">({item.actor_role})</span>
                  )}
                </div>
                <span className="font-mono text-[10px] text-slate-400">
                  {formatFullDateTime(item.created_at)}
                </span>
              </div>
              <p className="text-slate-700">{item.summary}</p>
            </div>
          ))
        )}
      </div>
    </div>
  );
};
