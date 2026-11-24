import React, { useCallback, useEffect, useMemo, useState } from 'react';
import {
  Sparkles,
  History,
  GitCompare,
  RotateCcw,
  Edit3,
  Image as ImageIcon,
  Save,
  Loader2,
  Check,
} from 'lucide-react';
import { api, ApiError } from '../../lib/api';
import { computeLineDiff, formatFullDateTime } from '../../lib/format';
import { Lightbox } from '../../components/Lightbox';
import { useToast } from '../../components/Toast';
import type { PersonaCurrent, PersonaVersion } from '../../types/api';

export const PersonaTab: React.FC = () => {
  const toast = useToast();
  const [current, setCurrent] = useState<PersonaCurrent | null>(null);
  const [versions, setVersions] = useState<PersonaVersion[]>([]);
  const [loading, setLoading] = useState(false);

  const [mode, setMode] = useState<'read' | 'edit' | 'diff'>('read');
  const [selectedVer, setSelectedVer] = useState<number | null>(null);
  const [diffBase, setDiffBase] = useState<number | null>(null);
  const [diffTarget, setDiffTarget] = useState<number | null>(null);

  const [editBody, setEditBody] = useState('');
  const [editReason, setEditReason] = useState('');
  const [saving, setSaving] = useState(false);

  const [refLightbox, setRefLightbox] = useState<string | null>(null);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const [p, vs] = await Promise.all([api.persona(), api.personaVersions()]);
      setCurrent(p);
      const list = vs.items || [];
      setVersions(list);
      setSelectedVer(p.current_version || list[0]?.version || null);
      if (list.length >= 2) {
        setDiffTarget(list[0].version);
        setDiffBase(list[1].version);
      } else if (list.length === 1) {
        setDiffTarget(list[0].version);
        setDiffBase(list[0].version);
      }
      setEditBody(p.body || '');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '加载人格信息失败', 'error');
    } finally {
      setLoading(false);
    }
  }, [toast]);

  useEffect(() => {
    load();
  }, [load]);

  const activeVersionObj = useMemo(
    () => versions.find((v) => v.version === selectedVer) || null,
    [versions, selectedVer],
  );

  const diffLines = useMemo(() => {
    if (mode !== 'diff') return [];
    const base = versions.find((v) => v.version === diffBase)?.body || '';
    const target = versions.find((v) => v.version === diffTarget)?.body || '';
    return computeLineDiff(base, target);
  }, [mode, versions, diffBase, diffTarget]);

  const handleSave = async () => {
    if (!editBody.trim() || !editReason.trim()) {
      toast.push('请填写人格正文和修订理由', 'warning');
      return;
    }
    setSaving(true);
    try {
      await api.updatePersona(editBody, editReason.trim());
      toast.push('已生成新人格版本', 'success');
      setEditReason('');
      setMode('read');
      await load();
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '保存失败', 'error');
    } finally {
      setSaving(false);
    }
  };

  const handleRollback = async (ver: number) => {
    const reason = window.prompt(`确认回滚到第 v${ver} 版？请输入回滚理由：`, `回退至第 ${ver} 版`);
    if (!reason || !reason.trim()) return;
    setSaving(true);
    try {
      await api.rollbackPersona(ver, reason.trim());
      toast.push(`已回滚至 v${ver} 并生成新版本`, 'success');
      setMode('read');
      await load();
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '回滚失败', 'error');
    } finally {
      setSaving(false);
    }
  };

  if (loading && !current) {
    return (
      <div className="flex h-64 items-center justify-center text-blue-500">
        <Loader2 className="h-6 w-6 animate-spin" />
      </div>
    );
  }

  return (
    <div className="flex h-full min-h-0 flex-col gap-3">
      {/* 顶部控制卡片 */}
      <div className="mio-card flex flex-wrap items-center justify-between gap-3 rounded-2xl px-4 py-3">
        <div className="flex items-center gap-3">
          <div className="flex h-10 w-10 items-center justify-center rounded-2xl bg-gradient-to-br from-blue-500 to-indigo-500 text-white shadow-sm">
            <Sparkles className="h-5 w-5" />
          </div>
          <div>
            <div className="flex items-center gap-2">
              <span className="text-sm font-bold text-blue-950">
                当前生效：v{current?.current_version ?? 0}
              </span>
              {current?.editor_kind && (
                <span className="rounded-full bg-blue-50 px-2 py-0.5 text-[10px] font-semibold text-blue-700">
                  by {current.editor_username || current.editor_kind}
                </span>
              )}
            </div>
            <p className="text-[11px] text-slate-500">
              {current?.reason || '暂无修订说明'} · {formatFullDateTime(current?.updated_at)}
            </p>
          </div>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          {current?.has_reference_image && current.reference_image_url && (
            <button
              type="button"
              onClick={() => setRefLightbox(current.reference_image_url!)}
              className="inline-flex cursor-pointer items-center gap-1.5 rounded-xl border border-blue-200 bg-white px-3 py-1.5 text-xs font-semibold text-blue-700 hover:bg-blue-50"
            >
              <ImageIcon className="h-3.5 w-3.5" />
              角色设定图鉴
            </button>
          )}
          <div className="flex items-center gap-1 rounded-xl bg-blue-50/80 p-1">
            <button
              type="button"
              onClick={() => setMode('read')}
              className={`cursor-pointer rounded-lg px-2.5 py-1 text-xs font-semibold transition ${
                mode === 'read' ? 'bg-white text-blue-700 shadow-xs' : 'text-slate-500'
              }`}
            >
              阅读
            </button>
            <button
              type="button"
              onClick={() => {
                setEditBody(current?.body || '');
                setMode('edit');
              }}
              className={`inline-flex cursor-pointer items-center gap-1 rounded-lg px-2.5 py-1 text-xs font-semibold transition ${
                mode === 'edit' ? 'bg-white text-blue-700 shadow-xs' : 'text-slate-500'
              }`}
            >
              <Edit3 className="h-3 w-3" />
              修订
            </button>
            <button
              type="button"
              onClick={() => setMode('diff')}
              className={`inline-flex cursor-pointer items-center gap-1 rounded-lg px-2.5 py-1 text-xs font-semibold transition ${
                mode === 'diff' ? 'bg-white text-blue-700 shadow-xs' : 'text-slate-500'
              }`}
            >
              <GitCompare className="h-3 w-3" />
              版本 Diff
            </button>
          </div>
        </div>
      </div>

      {/* 主体双栏 */}
      <div className="flex min-h-0 flex-1 flex-col gap-3 md:flex-row">
        {/* 左侧版本时间轴 */}
        <div className="mio-card flex min-h-0 w-full flex-col overflow-hidden rounded-2xl md:w-72 md:shrink-0">
          <div className="flex items-center gap-1.5 border-b border-blue-100 px-3.5 py-2.5 text-xs font-bold text-blue-950">
            <History className="h-3.5 w-3.5 text-blue-600" />
            演化历史 ({versions.length})
          </div>
          <div className="min-h-0 flex-1 divide-y divide-blue-50 overflow-y-auto">
            {versions.map((v) => {
              const isCurrent = v.version === current?.current_version;
              const isSelected = v.version === selectedVer && mode === 'read';
              return (
                <div
                  key={v.version}
                  onClick={() => {
                    setSelectedVer(v.version);
                    if (mode === 'edit') setMode('read');
                  }}
                  className={`cursor-pointer p-3 transition ${
                    isSelected ? 'bg-blue-50/90' : 'hover:bg-blue-50/40'
                  }`}
                >
                  <div className="flex items-center justify-between gap-2">
                    <span className="inline-flex items-center gap-1.5 text-xs font-bold text-blue-950">
                      v{v.version}
                      {isCurrent && (
                        <span className="inline-flex items-center gap-0.5 rounded-full bg-emerald-50 px-1.5 py-0.5 text-[10px] font-semibold text-emerald-700">
                          <Check className="h-2.5 w-2.5" />
                          当前
                        </span>
                      )}
                    </span>
                    <span className="rounded bg-white px-1.5 py-0.5 text-[10px] text-slate-500 ring-1 ring-blue-100">
                      {v.editor_username || v.editor_kind}
                    </span>
                  </div>
                  <p className="mt-1 line-clamp-2 text-[11px] text-slate-600">{v.reason || '无说明'}</p>
                  <div className="mt-1.5 flex items-center justify-between text-[10px] text-slate-400">
                    <span>{formatFullDateTime(v.created_at)}</span>
                    {!isCurrent && (
                      <button
                        type="button"
                        onClick={(e) => {
                          e.stopPropagation();
                          handleRollback(v.version);
                        }}
                        className="inline-flex cursor-pointer items-center gap-0.5 font-semibold text-blue-600 hover:underline"
                      >
                        <RotateCcw className="h-2.5 w-2.5" />
                        回滚
                      </button>
                    )}
                  </div>
                </div>
              );
            })}
          </div>
        </div>

        {/* 右侧阅读 / 编辑 / Diff 面板 */}
        <div className="mio-card flex min-h-0 flex-1 flex-col overflow-hidden rounded-2xl p-4 sm:p-5">
          {mode === 'read' && (
            <div className="flex min-h-0 flex-1 flex-col">
              <div className="mb-3 flex items-center justify-between border-b border-blue-100 pb-2.5">
                <span className="text-xs font-bold text-blue-950">
                  正在查看第 v{activeVersionObj?.version ?? current?.current_version ?? 0} 版
                </span>
                {activeVersionObj && activeVersionObj.version !== current?.current_version && (
                  <button
                    type="button"
                    onClick={() => handleRollback(activeVersionObj.version)}
                    className="inline-flex cursor-pointer items-center gap-1 rounded-lg bg-amber-50 px-2.5 py-1 text-xs font-semibold text-amber-800 ring-1 ring-amber-200 hover:bg-amber-100"
                  >
                    <RotateCcw className="h-3.5 w-3.5" />
                    回滚到此版本
                  </button>
                )}
              </div>
              <pre className="min-h-0 flex-1 overflow-y-auto whitespace-pre-wrap rounded-xl bg-blue-50/35 p-4 font-sans text-sm leading-relaxed text-blue-950">
                {activeVersionObj?.body ?? current?.body ?? '暂无人格正文'}
              </pre>
            </div>
          )}

          {mode === 'edit' && (
            <div className="flex min-h-0 flex-1 flex-col gap-3">
              <div className="flex flex-wrap items-center gap-2">
                <input
                  type="text"
                  value={editReason}
                  onChange={(e) => setEditReason(e.target.value)}
                  placeholder="填写本次修订理由（必填，将记入版本历史与审计）"
                  className="flex-1 rounded-xl border border-blue-200 bg-white px-3 py-2 text-xs text-blue-950 outline-none focus:border-blue-400"
                />
                <button
                  type="button"
                  disabled={saving}
                  onClick={handleSave}
                  className="inline-flex cursor-pointer items-center gap-1.5 rounded-xl bg-blue-600 px-4 py-2 text-xs font-semibold text-white shadow-sm hover:bg-blue-700 disabled:opacity-50"
                >
                  {saving ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Save className="h-3.5 w-3.5" />}
                  发布新版本
                </button>
              </div>
              <textarea
                value={editBody}
                onChange={(e) => setEditBody(e.target.value)}
                className="min-h-0 flex-1 resize-none rounded-xl border border-blue-200 bg-white p-4 font-mono text-xs leading-relaxed text-blue-950 outline-none focus:border-blue-400"
              />
            </div>
          )}

          {mode === 'diff' && (
            <div className="flex min-h-0 flex-1 flex-col gap-3">
              <div className="flex flex-wrap items-center gap-2 text-xs">
                <span className="font-semibold text-slate-500">基准版本</span>
                <select
                  value={diffBase ?? ''}
                  onChange={(e) => setDiffBase(Number(e.target.value))}
                  className="rounded-xl border border-blue-200 bg-white px-2.5 py-1.5 font-mono text-xs font-semibold text-blue-950"
                >
                  {versions.map((v) => (
                    <option key={v.version} value={v.version}>
                      v{v.version} ({v.editor_username || v.editor_kind})
                    </option>
                  ))}
                </select>
                <span className="text-slate-400">→</span>
                <span className="font-semibold text-slate-500">对比版本</span>
                <select
                  value={diffTarget ?? ''}
                  onChange={(e) => setDiffTarget(Number(e.target.value))}
                  className="rounded-xl border border-blue-200 bg-white px-2.5 py-1.5 font-mono text-xs font-semibold text-blue-950"
                >
                  {versions.map((v) => (
                    <option key={v.version} value={v.version}>
                      v{v.version} ({v.editor_username || v.editor_kind})
                    </option>
                  ))}
                </select>
              </div>
              <div className="min-h-0 flex-1 overflow-y-auto rounded-xl border border-blue-100 bg-slate-950 p-3 font-mono text-xs leading-relaxed">
                {diffLines.map((line, idx) => (
                  <div
                    key={idx}
                    className={`whitespace-pre-wrap px-2 py-0.5 ${
                      line.type === 'add'
                        ? 'bg-emerald-500/20 text-emerald-200'
                        : line.type === 'del'
                          ? 'bg-rose-500/20 text-rose-200'
                          : 'text-slate-300'
                    }`}
                  >
                    <span className="mr-2 inline-block w-3 select-none opacity-60">
                      {line.type === 'add' ? '+' : line.type === 'del' ? '-' : ' '}
                    </span>
                    {line.text || ' '}
                  </div>
                ))}
              </div>
            </div>
          )}
        </div>
      </div>

      <Lightbox src={refLightbox} alt="御坂澪角色设定图鉴" onClose={() => setRefLightbox(null)} />
    </div>
  );
};
