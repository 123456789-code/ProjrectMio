import React, { useCallback, useEffect, useState } from 'react';
import {
  Brain,
  Star,
  Search,
  Sparkles,
  EyeOff,
  Eye,
  Edit3,
  Check,
  X,
  Loader2,
  BookmarkCheck,
} from 'lucide-react';
import { api, ApiError } from '../../lib/api';
import { formatTime } from '../../lib/format';
import { useToast } from '../../components/Toast';
import type { MemoryEpisode, MemoryFact } from '../../types/api';

const TIER_META: Record<string, { label: string; badge: string; bar: string }> = {
  vivid: { label: '鲜明 Vivid', badge: 'bg-emerald-50 text-emerald-700 ring-emerald-200', bar: 'bg-emerald-500' },
  hazy: { label: '朦胧 Hazy', badge: 'bg-blue-50 text-blue-700 ring-blue-200', bar: 'bg-blue-500' },
  faint: { label: '淡远 Faint', badge: 'bg-amber-50 text-amber-700 ring-amber-200', bar: 'bg-amber-400' },
  faded: { label: '沉眠 Faded', badge: 'bg-slate-100 text-slate-500 ring-slate-200', bar: 'bg-slate-300' },
};

export const MemoryTab: React.FC = () => {
  const toast = useToast();
  const [layer, setLayer] = useState<'episodes' | 'facts'>('episodes');
  const [includeInactive, setIncludeInactive] = useState(false);
  const [query, setQuery] = useState('');
  const [loading, setLoading] = useState(false);
  const [consolidating, setConsolidating] = useState(false);

  const [episodes, setEpisodes] = useState<MemoryEpisode[]>([]);
  const [facts, setFacts] = useState<MemoryFact[]>([]);
  const [tierPreview, setTierPreview] = useState<Record<string, 'vivid' | 'hazy' | 'faint'>>({});

  // 编辑 L2
  const [editingEp, setEditingEp] = useState<MemoryEpisode | null>(null);
  const [epDraft, setEpDraft] = useState({ vivid_text: '', hazy_text: '', faint_text: '', importance: 0.7 });

  // 编辑 L3
  const [editingFactId, setEditingFactId] = useState<string | null>(null);
  const [factDraft, setFactDraft] = useState('');

  const load = useCallback(async () => {
    setLoading(true);
    try {
      if (layer === 'episodes') {
        const res = await api.episodes({
          include_disabled: includeInactive,
          q: query.trim() || undefined,
          limit: 80,
        });
        setEpisodes(res.items || []);
      } else {
        const res = await api.facts({ include_inactive: includeInactive });
        setFacts(res.items || []);
      }
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '加载记忆失败', 'error');
    } finally {
      setLoading(false);
    }
  }, [layer, includeInactive, query, toast]);

  useEffect(() => {
    load();
  }, [load]);

  const triggerConsolidate = async () => {
    setConsolidating(true);
    try {
      const res = await api.consolidateNow(false);
      toast.push(
        res.triggered
          ? `记忆整理已完成，处理了 ${res.processed_messages} 条消息`
          : '暂无待整理的增量消息或已达今日上限',
        res.triggered ? 'success' : 'info',
      );
      load();
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '触发记忆整理失败', 'error');
    } finally {
      setConsolidating(false);
    }
  };

  const togglePin = async (ep: MemoryEpisode) => {
    const nextPinned = !Boolean(ep.pinned);
    try {
      const updated = await api.patchEpisode(ep.episode_id, { pinned: nextPinned });
      setEpisodes((prev) => prev.map((x) => (x.episode_id === ep.episode_id ? updated : x)));
      toast.push(nextPinned ? '已置顶保护该记忆' : '已取消置顶', 'success');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '操作失败', 'error');
    }
  };

  const toggleEpDisabled = async (ep: MemoryEpisode) => {
    const nextDisabled = !Boolean(ep.disabled);
    try {
      const updated = await api.patchEpisode(ep.episode_id, { disabled: nextDisabled });
      setEpisodes((prev) =>
        includeInactive
          ? prev.map((x) => (x.episode_id === ep.episode_id ? updated : x))
          : prev.filter((x) => x.episode_id !== ep.episode_id),
      );
      toast.push(nextDisabled ? '已停用该情景记忆（并轮转会话上下文）' : '已重新启用记忆', 'success');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '操作失败', 'error');
    }
  };

  const saveEpEdit = async () => {
    if (!editingEp) return;
    try {
      const updated = await api.patchEpisode(editingEp.episode_id, epDraft);
      setEpisodes((prev) => prev.map((x) => (x.episode_id === editingEp.episode_id ? updated : x)));
      setEditingEp(null);
      toast.push('情景记忆已更新', 'success');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '更新失败', 'error');
    }
  };

  const saveFactEdit = async (factId: string) => {
    try {
      const updated = await api.patchFact(factId, { body: factDraft });
      setFacts((prev) => prev.map((x) => (x.fact_id === factId ? updated : x)));
      setEditingFactId(null);
      toast.push('事实记忆已更新', 'success');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '更新失败', 'error');
    }
  };

  const toggleFactState = async (fact: MemoryFact) => {
    const nextState = fact.state === 'active' ? 'disabled' : 'active';
    try {
      const updated = await api.patchFact(fact.fact_id, { state: nextState });
      setFacts((prev) =>
        includeInactive
          ? prev.map((x) => (x.fact_id === fact.fact_id ? updated : x))
          : prev.filter((x) => x.fact_id !== fact.fact_id),
      );
      toast.push(nextState === 'disabled' ? '已停用该事实' : '已重新启用事实', 'success');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '操作失败', 'error');
    }
  };

  const filteredFacts = facts.filter((f) => {
    if (!query.trim()) return true;
    const q = query.trim().toLowerCase();
    return (
      f.subject.toLowerCase().includes(q) ||
      f.body.toLowerCase().includes(q) ||
      f.category.toLowerCase().includes(q)
    );
  });

  return (
    <div className="flex h-full min-h-0 flex-col gap-3">
      {/* 顶部控制条 */}
      <div className="mio-card flex flex-wrap items-center justify-between gap-3 rounded-2xl px-4 py-3">
        <div className="flex items-center gap-1.5 rounded-xl bg-blue-50/80 p-1">
          <button
            type="button"
            onClick={() => setLayer('episodes')}
            className={`cursor-pointer rounded-lg px-3 py-1.5 text-xs font-semibold transition ${
              layer === 'episodes' ? 'bg-white text-blue-700 shadow-xs' : 'text-slate-500 hover:text-blue-900'
            }`}
          >
            L2 情景经历
          </button>
          <button
            type="button"
            onClick={() => setLayer('facts')}
            className={`cursor-pointer rounded-lg px-3 py-1.5 text-xs font-semibold transition ${
              layer === 'facts' ? 'bg-white text-blue-700 shadow-xs' : 'text-slate-500 hover:text-blue-900'
            }`}
          >
            L3 精确事实
          </button>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          <div className="relative">
            <Search className="pointer-events-none absolute left-2.5 top-1/2 h-3.5 w-3.5 -translate-y-1/2 text-slate-400" />
            <input
              type="text"
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              placeholder="筛选关键词..."
              className="w-40 rounded-xl border border-blue-200/80 bg-white py-1.5 pl-8 pr-3 text-xs text-blue-950 outline-none focus:border-blue-400 sm:w-52"
            />
          </div>

          <label className="flex cursor-pointer items-center gap-1.5 rounded-xl border border-blue-100 bg-white px-2.5 py-1.5 text-xs text-slate-600">
            <input
              type="checkbox"
              checked={includeInactive}
              onChange={(e) => setIncludeInactive(e.target.checked)}
              className="accent-blue-600"
            />
            显示已停用/历史
          </label>

          <button
            type="button"
            disabled={consolidating}
            onClick={triggerConsolidate}
            className="inline-flex cursor-pointer items-center gap-1.5 rounded-xl bg-gradient-to-r from-blue-600 to-blue-500 px-3 py-1.5 text-xs font-semibold text-white shadow-sm transition hover:from-blue-700 hover:to-blue-600 disabled:opacity-50"
          >
            {consolidating ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Sparkles className="h-3.5 w-3.5" />}
            立即整理
          </button>
        </div>
      </div>

      {/* 内容网格 */}
      <div className="min-h-0 flex-1 overflow-y-auto pr-0.5">
        {loading ? (
          <div className="flex h-52 items-center justify-center text-blue-500">
            <Loader2 className="h-6 w-6 animate-spin" />
          </div>
        ) : layer === 'episodes' ? (
          episodes.length === 0 ? (
            <div className="mio-card flex h-56 flex-col items-center justify-center rounded-2xl text-slate-400">
              <Brain className="h-8 w-8 opacity-40" />
              <p className="mt-2 text-xs">暂无情景经历记忆</p>
            </div>
          ) : (
            <div className="grid gap-3 md:grid-cols-2">
              {episodes.map((ep) => {
                const tierInfo = TIER_META[ep.current_tier] || TIER_META.faded;
                const pct = Math.max(0, Math.min(100, Math.round((ep.current_clarity || 0) * 100)));
                const activeView =
                  tierPreview[ep.episode_id] ||
                  (ep.current_tier === 'hazy' || ep.current_tier === 'faint' ? ep.current_tier : 'vivid');
                const pinned = Boolean(ep.pinned);
                const disabled = Boolean(ep.disabled);

                return (
                  <div
                    key={ep.episode_id}
                    className={`mio-card flex flex-col justify-between rounded-2xl p-4 transition ${
                      disabled ? 'opacity-60 grayscale-[35%]' : ''
                    }`}
                  >
                    <div>
                      <div className="flex items-start justify-between gap-2">
                        <div className="min-w-0">
                          <div className="flex items-center gap-1.5">
                            {pinned && <Star className="h-3.5 w-3.5 shrink-0 fill-amber-400 text-amber-500" />}
                            <h4 className="truncate text-sm font-bold text-blue-950">{ep.title}</h4>
                          </div>
                          <div className="mt-1 flex flex-wrap items-center gap-1.5 text-[10px] text-slate-400">
                            <span className={`rounded-full px-2 py-0.5 font-semibold ring-1 ${tierInfo.badge}`}>
                              {tierInfo.label} · {pct}%
                            </span>
                            <span>半衰期 {ep.half_life_days}d</span>
                            <span>强化 {ep.reinforce_count} 次</span>
                            <span>{formatTime(ep.occurred_at)}</span>
                          </div>
                        </div>

                        <div className="flex shrink-0 items-center gap-1">
                          <button
                            type="button"
                            onClick={() => togglePin(ep)}
                            title={pinned ? '取消置顶' : '置顶记忆（防遗忘）'}
                            className={`cursor-pointer rounded-lg p-1.5 transition ${
                              pinned
                                ? 'bg-amber-50 text-amber-500'
                                : 'text-slate-400 hover:bg-blue-50 hover:text-amber-500'
                            }`}
                          >
                            <Star className={`h-3.5 w-3.5 ${pinned ? 'fill-amber-400' : ''}`} />
                          </button>
                          <button
                            type="button"
                            onClick={() => {
                              setEditingEp(ep);
                              setEpDraft({
                                vivid_text: ep.vivid_text,
                                hazy_text: ep.hazy_text,
                                faint_text: ep.faint_text,
                                importance: ep.importance,
                              });
                            }}
                            title="编辑三层文案"
                            className="cursor-pointer rounded-lg p-1.5 text-slate-400 hover:bg-blue-50 hover:text-blue-600"
                          >
                            <Edit3 className="h-3.5 w-3.5" />
                          </button>
                          <button
                            type="button"
                            onClick={() => toggleEpDisabled(ep)}
                            title={disabled ? '启用记忆' : '停用记忆'}
                            className="cursor-pointer rounded-lg p-1.5 text-slate-400 hover:bg-rose-50 hover:text-rose-600"
                          >
                            {disabled ? <Eye className="h-3.5 w-3.5" /> : <EyeOff className="h-3.5 w-3.5" />}
                          </button>
                        </div>
                      </div>

                      {/* 清晰度进度条 */}
                      <div className="mt-2.5 h-1.5 w-full overflow-hidden rounded-full bg-blue-100/70">
                        <div className={`h-full rounded-full transition-all ${tierInfo.bar}`} style={{ width: `${pct}%` }} />
                      </div>

                      {/* 三层衰减文案切换 */}
                      <div className="mt-3 flex gap-1">
                        {(['vivid', 'hazy', 'faint'] as const).map((k) => (
                          <button
                            key={k}
                            type="button"
                            onClick={() => setTierPreview((p) => ({ ...p, [ep.episode_id]: k }))}
                            className={`cursor-pointer rounded-lg px-2 py-0.5 text-[10px] font-semibold transition ${
                              activeView === k
                                ? 'bg-blue-600 text-white'
                                : 'bg-blue-50/70 text-blue-700/70 hover:bg-blue-100/70'
                            }`}
                          >
                            {k === 'vivid' ? '鲜明层' : k === 'hazy' ? '朦胧层' : '淡远层'}
                          </button>
                        ))}
                      </div>

                      <p className="mt-2 rounded-xl bg-blue-50/40 p-2.5 text-xs leading-relaxed text-slate-700">
                        {activeView === 'vivid'
                          ? ep.vivid_text
                          : activeView === 'hazy'
                            ? ep.hazy_text
                            : ep.faint_text}
                      </p>
                    </div>
                  </div>
                );
              })}
            </div>
          )
        ) : filteredFacts.length === 0 ? (
          <div className="mio-card flex h-56 flex-col items-center justify-center rounded-2xl text-slate-400">
            <BookmarkCheck className="h-8 w-8 opacity-40" />
            <p className="mt-2 text-xs">暂无精确事实记录</p>
          </div>
        ) : (
          <div className="space-y-2.5">
            {filteredFacts.map((fact) => {
              const isEditing = editingFactId === fact.fact_id;
              return (
                <div
                  key={fact.fact_id}
                  className={`mio-card rounded-2xl p-4 ${fact.state !== 'active' ? 'opacity-65' : ''}`}
                >
                  <div className="flex items-start justify-between gap-2">
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="rounded-lg bg-blue-50 px-2 py-0.5 text-[11px] font-bold text-blue-700">
                        {fact.category}
                      </span>
                      <span className="text-sm font-bold text-blue-950">{fact.subject}</span>
                      <span className="font-mono text-[10px] text-slate-400">v{fact.version}</span>
                      <span
                        className={`rounded-full px-2 py-0.5 text-[10px] font-semibold ${
                          fact.state === 'active'
                            ? 'bg-emerald-50 text-emerald-700'
                            : fact.state === 'superseded'
                              ? 'bg-slate-100 text-slate-500'
                              : 'bg-rose-50 text-rose-600'
                        }`}
                      >
                        {fact.state}
                      </span>
                    </div>

                    <div className="flex items-center gap-1">
                      <button
                        type="button"
                        onClick={() => {
                          setEditingFactId(fact.fact_id);
                          setFactDraft(fact.body);
                        }}
                        className="cursor-pointer rounded-lg p-1.5 text-slate-400 hover:bg-blue-50 hover:text-blue-600"
                        title="编辑事实"
                      >
                        <Edit3 className="h-3.5 w-3.5" />
                      </button>
                      {fact.state !== 'superseded' && (
                        <button
                          type="button"
                          onClick={() => toggleFactState(fact)}
                          className="cursor-pointer rounded-lg p-1.5 text-slate-400 hover:bg-rose-50 hover:text-rose-600"
                          title={fact.state === 'active' ? '停用' : '重新启用'}
                        >
                          {fact.state === 'active' ? <EyeOff className="h-3.5 w-3.5" /> : <Eye className="h-3.5 w-3.5" />}
                        </button>
                      )}
                    </div>
                  </div>

                  {isEditing ? (
                    <div className="mt-2.5 space-y-2">
                      <textarea
                        rows={3}
                        value={factDraft}
                        onChange={(e) => setFactDraft(e.target.value)}
                        className="w-full rounded-xl border border-blue-200 bg-white p-2.5 text-xs text-blue-950 outline-none focus:border-blue-400"
                      />
                      <div className="flex justify-end gap-2">
                        <button
                          type="button"
                          onClick={() => setEditingFactId(null)}
                          className="cursor-pointer rounded-lg px-2.5 py-1 text-xs text-slate-500 hover:bg-slate-100"
                        >
                          取消
                        </button>
                        <button
                          type="button"
                          onClick={() => saveFactEdit(fact.fact_id)}
                          className="inline-flex cursor-pointer items-center gap-1 rounded-lg bg-blue-600 px-3 py-1 text-xs font-semibold text-white hover:bg-blue-700"
                        >
                          <Check className="h-3.5 w-3.5" />
                          保存
                        </button>
                      </div>
                    </div>
                  ) : (
                    <p className="mt-2 text-xs leading-relaxed text-slate-700">{fact.body}</p>
                  )}
                </div>
              );
            })}
          </div>
        )}
      </div>

      {/* L2 编辑弹窗 */}
      {editingEp && (
        <div
          className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/45 p-4 backdrop-blur-xs"
          onClick={() => setEditingEp(null)}
        >
          <div
            className="animate-mio-pop w-full max-w-lg rounded-3xl bg-white p-5 shadow-2xl"
            onClick={(e) => e.stopPropagation()}
          >
            <div className="flex items-center justify-between border-b border-blue-100 pb-3">
              <h3 className="text-sm font-bold text-blue-950">编辑情景记忆 · {editingEp.title}</h3>
              <button
                type="button"
                onClick={() => setEditingEp(null)}
                className="rounded-full p-1 text-slate-400 hover:bg-slate-100"
              >
                <X className="h-4 w-4" />
              </button>
            </div>
            <div className="mt-4 space-y-3 text-xs">
              <div>
                <label className="mb-1 block font-semibold text-emerald-700">鲜明层 (vivid_text)</label>
                <textarea
                  rows={3}
                  value={epDraft.vivid_text}
                  onChange={(e) => setEpDraft((d) => ({ ...d, vivid_text: e.target.value }))}
                  className="w-full rounded-xl border border-blue-200 p-2.5 outline-none focus:border-blue-400"
                />
              </div>
              <div>
                <label className="mb-1 block font-semibold text-blue-700">朦胧层 (hazy_text)</label>
                <textarea
                  rows={2}
                  value={epDraft.hazy_text}
                  onChange={(e) => setEpDraft((d) => ({ ...d, hazy_text: e.target.value }))}
                  className="w-full rounded-xl border border-blue-200 p-2.5 outline-none focus:border-blue-400"
                />
              </div>
              <div>
                <label className="mb-1 block font-semibold text-amber-700">淡远层 (faint_text)</label>
                <textarea
                  rows={2}
                  value={epDraft.faint_text}
                  onChange={(e) => setEpDraft((d) => ({ ...d, faint_text: e.target.value }))}
                  className="w-full rounded-xl border border-blue-200 p-2.5 outline-none focus:border-blue-400"
                />
              </div>
              <div>
                <label className="mb-1 flex justify-between font-semibold text-blue-950">
                  <span>重要度 (importance)</span>
                  <span className="font-mono text-blue-600">{epDraft.importance.toFixed(2)}</span>
                </label>
                <input
                  type="range"
                  min={0.1}
                  max={1}
                  step={0.05}
                  value={epDraft.importance}
                  onChange={(e) => setEpDraft((d) => ({ ...d, importance: Number(e.target.value) }))}
                  className="w-full accent-blue-600"
                />
              </div>
            </div>
            <div className="mt-5 flex justify-end gap-2">
              <button
                type="button"
                onClick={() => setEditingEp(null)}
                className="cursor-pointer rounded-xl px-4 py-2 text-xs font-medium text-slate-600 hover:bg-slate-100"
              >
                取消
              </button>
              <button
                type="button"
                onClick={saveEpEdit}
                className="cursor-pointer rounded-xl bg-blue-600 px-4 py-2 text-xs font-semibold text-white hover:bg-blue-700"
              >
                保存修改
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
};
