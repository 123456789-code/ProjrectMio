import React, { useCallback, useEffect, useState } from 'react';
import {
  Compass,
  Plus,
  Trash2,
  Sparkles,
  Bell,
  Eye,
  Loader2,
  X,
  Check,
  Edit3,
} from 'lucide-react';
import { api, ApiError } from '../../lib/api';
import { formatFullDateTime, formatTime } from '../../lib/format';
import { useToast } from '../../components/Toast';
import type { InitiativeEventItem, PoiItem, ReminderItem } from '../../types/api';

interface InitiativeTabProps {
  onInspectTrace: (traceId: string) => void;
}

export const InitiativeTab: React.FC<InitiativeTabProps> = ({ onInspectTrace }) => {
  const toast = useToast();
  const [pois, setPois] = useState<PoiItem[]>([]);
  const [events, setEvents] = useState<InitiativeEventItem[]>([]);
  const [reminders, setReminders] = useState<ReminderItem[]>([]);
  const [includeArchived, setIncludeArchived] = useState(false);
  const [loading, setLoading] = useState(false);
  const [triggering, setTriggering] = useState(false);

  const [poiModal, setPoiModal] = useState<{
    editingId: string | null;
    title: string;
    description: string;
    status: string;
    priority: number;
    notes: string;
  } | null>(null);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const [p, e, r] = await Promise.all([
        api.pois(includeArchived),
        api.initiativeEvents(50),
        api.reminders('pending'),
      ]);
      setPois(p.items || []);
      setEvents(e.items || []);
      setReminders(r.items || []);
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '加载自主活动数据失败', 'error');
    } finally {
      setLoading(false);
    }
  }, [includeArchived, toast]);

  useEffect(() => {
    load();
  }, [load]);

  const handleTriggerNow = async () => {
    setTriggering(true);
    try {
      const res = await api.triggerInitiative();
      toast.push('已给予御坂澪一次自主思考机会', 'success');
      await load();
      if (res.trace_id) {
        // 提示可查看
      }
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '触发自主思考失败', 'error');
    } finally {
      setTriggering(false);
    }
  };

  const savePoi = async () => {
    if (!poiModal || !poiModal.title.trim()) {
      toast.push('请输入兴趣点标题', 'warning');
      return;
    }
    try {
      if (poiModal.editingId) {
        await api.patchPoi(poiModal.editingId, {
          title: poiModal.title.trim(),
          description: poiModal.description,
          status: poiModal.status,
          priority: poiModal.priority,
          notes: poiModal.notes,
        });
        toast.push('兴趣点已更新', 'success');
      } else {
        await api.createPoi({
          title: poiModal.title.trim(),
          description: poiModal.description,
          status: poiModal.status,
          priority: poiModal.priority,
          notes: poiModal.notes,
        });
        toast.push('已新增兴趣点', 'success');
      }
      setPoiModal(null);
      load();
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '保存失败', 'error');
    }
  };

  const removePoi = async (id: string) => {
    if (!window.confirm('确认删除该兴趣点？')) return;
    try {
      await api.deletePoi(id);
      toast.push('已删除兴趣点', 'success');
      load();
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '删除失败', 'error');
    }
  };

  const cancelReminder = async (id: string) => {
    try {
      await api.cancelReminder(id);
      toast.push('已取消该待触发提醒', 'success');
      load();
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '取消失败', 'error');
    }
  };

  return (
    <div className="flex h-full min-h-0 flex-col gap-3">
      {/* 顶部动作栏 */}
      <div className="mio-card flex flex-wrap items-center justify-between gap-3 rounded-2xl px-4 py-3">
        <div className="flex items-center gap-2.5">
          <div className="flex h-9 w-9 items-center justify-center rounded-xl bg-blue-50 text-blue-600">
            <Compass className="h-5 w-5" />
          </div>
          <div>
            <div className="text-sm font-bold text-blue-950">自主思考与自由兴趣点 (POI)</div>
            <div className="text-[11px] text-slate-500">
              澪会在活跃时段依据兴趣点与对话节奏自主决定是否联系你
            </div>
          </div>
        </div>
        <button
          type="button"
          disabled={triggering}
          onClick={handleTriggerNow}
          className="inline-flex cursor-pointer items-center gap-1.5 rounded-xl bg-gradient-to-r from-blue-600 to-indigo-500 px-4 py-2 text-xs font-semibold text-white shadow-md shadow-blue-600/20 transition hover:from-blue-700 hover:to-indigo-600 disabled:opacity-50"
        >
          {triggering ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Sparkles className="h-3.5 w-3.5" />}
          给澪一次自主思考机会
        </button>
      </div>

      {/* 三块内容区 */}
      <div className="grid min-h-0 flex-1 gap-3 overflow-y-auto lg:grid-cols-12">
        {/* 左栏：POI 列表 + 提醒 */}
        <div className="flex flex-col gap-3 lg:col-span-5">
          <div className="mio-card flex flex-col rounded-2xl p-4">
            <div className="mb-3 flex items-center justify-between">
              <h4 className="text-xs font-bold text-blue-950">兴趣点清单 ({pois.length})</h4>
              <div className="flex items-center gap-2">
                <label className="flex cursor-pointer items-center gap-1 text-[11px] text-slate-500">
                  <input
                    type="checkbox"
                    checked={includeArchived}
                    onChange={(e) => setIncludeArchived(e.target.checked)}
                    className="accent-blue-600"
                  />
                  含归档
                </label>
                <button
                  type="button"
                  onClick={() =>
                    setPoiModal({
                      editingId: null,
                      title: '',
                      description: '',
                      status: 'active',
                      priority: 50,
                      notes: '',
                    })
                  }
                  className="inline-flex cursor-pointer items-center gap-1 rounded-lg bg-blue-50 px-2.5 py-1 text-[11px] font-semibold text-blue-700 hover:bg-blue-100"
                >
                  <Plus className="h-3 w-3" />
                  新增
                </button>
              </div>
            </div>

            {loading && pois.length === 0 ? (
              <div className="py-8 text-center text-blue-500">
                <Loader2 className="mx-auto h-5 w-5 animate-spin" />
              </div>
            ) : pois.length === 0 ? (
              <p className="py-8 text-center text-xs text-slate-400">暂无兴趣点</p>
            ) : (
              <div className="space-y-2">
                {pois.map((p) => (
                  <div key={p.poi_id} className="rounded-xl border border-blue-100 bg-blue-50/30 p-3 text-xs">
                    <div className="flex items-start justify-between gap-2">
                      <div>
                        <div className="flex items-center gap-1.5">
                          <span className="font-bold text-blue-950">{p.title}</span>
                          <span
                            className={`rounded-full px-1.5 py-0.5 text-[10px] font-semibold ${
                              p.status === 'active'
                                ? 'bg-emerald-50 text-emerald-700'
                                : p.status === 'paused'
                                  ? 'bg-amber-50 text-amber-700'
                                  : 'bg-slate-100 text-slate-500'
                            }`}
                          >
                            {p.status}
                          </span>
                          <span className="font-mono text-[10px] text-blue-600">P{p.priority}</span>
                        </div>
                        {p.description && <p className="mt-1 text-slate-600">{p.description}</p>}
                        {p.notes && <p className="mt-1 text-[11px] text-slate-400">备注：{p.notes}</p>}
                      </div>
                      <div className="flex shrink-0 items-center gap-1">
                        <button
                          type="button"
                          onClick={() =>
                            setPoiModal({
                              editingId: p.poi_id,
                              title: p.title,
                              description: p.description || '',
                              status: p.status,
                              priority: p.priority,
                              notes: p.notes || '',
                            })
                          }
                          className="cursor-pointer rounded p-1 text-slate-400 hover:bg-blue-100 hover:text-blue-700"
                        >
                          <Edit3 className="h-3.5 w-3.5" />
                        </button>
                        <button
                          type="button"
                          onClick={() => removePoi(p.poi_id)}
                          className="cursor-pointer rounded p-1 text-slate-400 hover:bg-rose-50 hover:text-rose-600"
                        >
                          <Trash2 className="h-3.5 w-3.5" />
                        </button>
                      </div>
                    </div>
                  </div>
                ))}
              </div>
            )}
          </div>

          {/* 待触发提醒 */}
          <div className="mio-card flex flex-col rounded-2xl p-4">
            <h4 className="mb-3 flex items-center gap-1.5 text-xs font-bold text-blue-950">
              <Bell className="h-3.5 w-3.5 text-amber-500" />
              待触发提醒 ({reminders.length})
            </h4>
            {reminders.length === 0 ? (
              <p className="py-5 text-center text-xs text-slate-400">暂无待触发的提醒</p>
            ) : (
              <div className="space-y-2">
                {reminders.map((r) => (
                  <div
                    key={r.reminder_id}
                    className="flex items-center justify-between gap-2 rounded-xl border border-amber-100 bg-amber-50/40 px-3 py-2 text-xs"
                  >
                    <div className="min-w-0">
                      <div className="truncate font-semibold text-blue-950">{r.topic}</div>
                      <div className="text-[10px] text-amber-700">
                        预计触发：{formatFullDateTime(r.due_at)}
                      </div>
                    </div>
                    <button
                      type="button"
                      onClick={() => cancelReminder(r.reminder_id)}
                      className="cursor-pointer rounded-lg px-2 py-1 text-[11px] font-semibold text-rose-600 hover:bg-rose-50"
                    >
                      取消
                    </button>
                  </div>
                ))}
              </div>
            )}
          </div>
        </div>

        {/* 右栏：自主唤醒时间线 */}
        <div className="mio-card flex flex-col rounded-2xl p-4 lg:col-span-7">
          <h4 className="mb-3 text-xs font-bold text-blue-950">自主唤醒时间线 ({events.length})</h4>
          {events.length === 0 ? (
            <p className="py-12 text-center text-xs text-slate-400">暂无自主活动记录</p>
          ) : (
            <div className="space-y-2.5">
              {events.map((ev) => (
                <div key={ev.event_id} className="rounded-xl border border-blue-100 bg-white p-3.5 text-xs">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <div className="flex items-center gap-1.5">
                      <span className="rounded-lg bg-blue-50 px-2 py-0.5 font-semibold text-blue-700">
                        {ev.trigger_kind}
                      </span>
                      {ev.action_taken ? (
                        <span className="rounded-lg bg-emerald-50 px-2 py-0.5 font-semibold text-emerald-700">
                          {ev.action_taken}
                        </span>
                      ) : (
                        <span className="rounded-lg bg-slate-100 px-2 py-0.5 text-slate-500">
                          跳过{ev.skip_reason ? ` · ${ev.skip_reason}` : ''}
                        </span>
                      )}
                    </div>
                    <div className="flex items-center gap-2">
                      <span className="font-mono text-[10px] text-slate-400">
                        {formatTime(ev.triggered_at, true)}
                      </span>
                      {ev.trace_id && (
                        <button
                          type="button"
                          onClick={() => onInspectTrace(ev.trace_id!)}
                          className="inline-flex cursor-pointer items-center gap-1 rounded-lg bg-blue-50 px-2 py-0.5 text-[11px] font-semibold text-blue-700 hover:bg-blue-100"
                        >
                          <Eye className="h-3 w-3" />
                          透视
                        </button>
                      )}
                    </div>
                  </div>
                  {ev.decision_summary && (
                    <p className="mt-2 leading-relaxed text-slate-700">{ev.decision_summary}</p>
                  )}
                </div>
              ))}
            </div>
          )}
        </div>
      </div>

      {/* POI 新增/编辑弹窗 */}
      {poiModal && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/45 p-4 backdrop-blur-xs"
          onClick={() => setPoiModal(null)}
        >
          <div
            className="animate-mio-pop w-full max-w-md rounded-3xl bg-white p-5 shadow-2xl"
            onClick={(e) => e.stopPropagation()}
          >
            <div className="flex items-center justify-between border-b border-blue-100 pb-3">
              <h3 className="text-sm font-bold text-blue-950">
                {poiModal.editingId ? '编辑兴趣点' : '新增兴趣点'}
              </h3>
              <button
                type="button"
                onClick={() => setPoiModal(null)}
                className="rounded-full p-1 text-slate-400 hover:bg-slate-100"
              >
                <X className="h-4 w-4" />
              </button>
            </div>
            <div className="mt-4 space-y-3 text-xs">
              <div>
                <label className="mb-1 block font-semibold text-blue-950">标题 *</label>
                <input
                  type="text"
                  value={poiModal.title}
                  onChange={(e) => setPoiModal({ ...poiModal, title: e.target.value })}
                  className="w-full rounded-xl border border-blue-200 px-3 py-2 outline-none focus:border-blue-400"
                />
              </div>
              <div>
                <label className="mb-1 block font-semibold text-blue-950">描述</label>
                <textarea
                  rows={2}
                  value={poiModal.description}
                  onChange={(e) => setPoiModal({ ...poiModal, description: e.target.value })}
                  className="w-full rounded-xl border border-blue-200 p-2.5 outline-none focus:border-blue-400"
                />
              </div>
              <div className="grid grid-cols-2 gap-3">
                <div>
                  <label className="mb-1 block font-semibold text-blue-950">状态</label>
                  <select
                    value={poiModal.status}
                    onChange={(e) => setPoiModal({ ...poiModal, status: e.target.value })}
                    className="w-full rounded-xl border border-blue-200 bg-white px-2.5 py-2 outline-none"
                  >
                    <option value="active">active (活跃)</option>
                    <option value="paused">paused (暂停)</option>
                    <option value="archived">archived (归档)</option>
                  </select>
                </div>
                <div>
                  <label className="mb-1 flex justify-between font-semibold text-blue-950">
                    <span>优先级</span>
                    <span className="font-mono text-blue-600">{poiModal.priority}</span>
                  </label>
                  <input
                    type="range"
                    min={0}
                    max={100}
                    value={poiModal.priority}
                    onChange={(e) => setPoiModal({ ...poiModal, priority: Number(e.target.value) })}
                    className="mt-2 w-full accent-blue-600"
                  />
                </div>
              </div>
              <div>
                <label className="mb-1 block font-semibold text-blue-950">备注</label>
                <input
                  type="text"
                  value={poiModal.notes}
                  onChange={(e) => setPoiModal({ ...poiModal, notes: e.target.value })}
                  className="w-full rounded-xl border border-blue-200 px-3 py-2 outline-none focus:border-blue-400"
                />
              </div>
            </div>
            <div className="mt-5 flex justify-end gap-2">
              <button
                type="button"
                onClick={() => setPoiModal(null)}
                className="cursor-pointer rounded-xl px-4 py-2 text-xs text-slate-600 hover:bg-slate-100"
              >
                取消
              </button>
              <button
                type="button"
                onClick={savePoi}
                className="inline-flex cursor-pointer items-center gap-1 rounded-xl bg-blue-600 px-4 py-2 text-xs font-semibold text-white hover:bg-blue-700"
              >
                <Check className="h-3.5 w-3.5" />
                保存
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
};
