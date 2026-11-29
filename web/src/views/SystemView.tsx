import React, { useCallback, useEffect, useState } from 'react';
import {
  Server,
  Cpu,
  HardDrive,
  BarChart3,
  Plug,
  RefreshCw,
  Power,
  RotateCcw,
  Save,
  Terminal,
  Send,
  Loader2,
  AlertTriangle,
} from 'lucide-react';
import { api, ApiError } from '../lib/api';
import { channelLabel, formatBytes, formatDuration, formatTime } from '../lib/format';
import { useToast } from '../components/Toast';
import type {
  ChannelStatusItem,
  DeliveryItem,
  MeProfile,
  RuntimeConfigData,
  SystemStatusSnapshot,
} from '../types/api';

interface SystemViewProps {
  me: MeProfile;
}

export const SystemView: React.FC<SystemViewProps> = ({ me }) => {
  const toast = useToast();
  const isAdmin = me.role === 'owner' || me.role === 'root';

  const [subTab, setSubTab] = useState<'overview' | 'config' | 'deliveries' | 'logs'>('overview');
  const [status, setStatus] = useState<SystemStatusSnapshot | null>(null);
  const [channels, setChannels] = useState<ChannelStatusItem[]>([]);
  const [config, setConfig] = useState<RuntimeConfigData | null>(null);
  const [deliveries, setDeliveries] = useState<DeliveryItem[]>([]);
  const [logs, setLogs] = useState<string[]>([]);
  const [logFilter, setLogFilter] = useState('');

  const [loading, setLoading] = useState(false);
  const [savingConfig, setSavingConfig] = useState(false);
  const [busyAction, setBusyAction] = useState<string | null>(null);

  const loadOverview = useCallback(async () => {
    setLoading(true);
    try {
      const s = await api.status();
      setStatus(s);
      setChannels(s.channels || []);
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '加载系统状态失败', 'error');
    } finally {
      setLoading(false);
    }
  }, [toast]);

  const loadConfig = useCallback(async () => {
    if (!isAdmin) return;
    try {
      const c = await api.config();
      setConfig(c);
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '加载热配置失败', 'error');
    }
  }, [isAdmin, toast]);

  const loadDeliveries = useCallback(async () => {
    if (!isAdmin) return;
    try {
      const d = await api.deliveries({ limit: 60 });
      setDeliveries(d.items || []);
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '加载投递账本失败', 'error');
    }
  }, [isAdmin, toast]);

  const loadLogs = useCallback(async () => {
    if (!isAdmin) return;
    try {
      const res = await api.logs(250);
      setLogs(res.lines || []);
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '加载日志失败', 'error');
    }
  }, [isAdmin, toast]);

  useEffect(() => {
    loadOverview();
  }, [loadOverview]);

  useEffect(() => {
    if (subTab === 'config' && !config) loadConfig();
    if (subTab === 'deliveries') loadDeliveries();
    if (subTab === 'logs') loadLogs();
  }, [subTab, config, loadConfig, loadDeliveries, loadLogs]);

  const toggleChannel = async (ch: ChannelStatusItem) => {
    setBusyAction(`ch:${ch.channel_id}`);
    try {
      const updated = await api.toggleChannel(ch.channel_id, !ch.enabled);
      setChannels((prev) => prev.map((c) => (c.channel_id === ch.channel_id ? updated : c)));
      toast.push(`${ch.display_name} 已${updated.enabled ? '启用' : '停用'}`, 'success');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '切换通道失败', 'error');
    } finally {
      setBusyAction(null);
    }
  };

  const reconnectChannel = async (ch: ChannelStatusItem) => {
    setBusyAction(`rec:${ch.channel_id}`);
    try {
      const updated = await api.reconnectChannel(ch.channel_id);
      setChannels((prev) => prev.map((c) => (c.channel_id === ch.channel_id ? updated : c)));
      toast.push(`已触发 ${ch.display_name} 重连`, 'success');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '重连失败', 'error');
    } finally {
      setBusyAction(null);
    }
  };

  const saveConfig = async () => {
    if (!config) return;
    setSavingConfig(true);
    try {
      const updated = await api.patchConfig(config);
      setConfig(updated);
      toast.push('运行配置已热更新并立即生效', 'success');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '保存配置失败', 'error');
    } finally {
      setSavingConfig(false);
    }
  };

  const retryDelivery = async (id: string) => {
    setBusyAction(`del:${id}`);
    try {
      const updated = await api.retryDelivery(id);
      setDeliveries((prev) => prev.map((d) => (d.delivery_id === id ? updated : d)));
      toast.push(`重试投递结果：${updated.status}`, 'info');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '重试失败', 'error');
    } finally {
      setBusyAction(null);
    }
  };

  const restartKernel = async () => {
    if (!window.confirm('确认重建模型内核进程？若澪正在回复中，请等待本轮结束后再试。')) return;
    setBusyAction('kernel');
    try {
      await api.restartKernel();
      toast.push('模型内核已重建', 'success');
      loadOverview();
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '重启内核失败', 'error');
    } finally {
      setBusyAction(null);
    }
  };

  const restartHost = async () => {
    if (!window.confirm('确认触发宿主优雅重启（退出码 75，由托盘或 systemd 自动拉起）？')) return;
    setBusyAction('host');
    try {
      await api.restartHost();
      toast.push('已下发宿主重启指令，稍后将自动重连...', 'warning');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '触发重启失败', 'error');
    } finally {
      setBusyAction(null);
    }
  };

  const storageWarn =
    status && status.storage.attachments_bytes >= status.storage.attachments_warn_bytes;

  return (
    <div className="flex h-full min-h-0 flex-col overflow-hidden p-3 sm:p-5">
      {/* 顶部标题与分段 */}
      <div className="mb-3.5 flex shrink-0 flex-wrap items-center justify-between gap-2">
        <div>
          <h1 className="text-lg font-bold tracking-tight text-blue-950">系统与状态控制台</h1>
          <p className="text-xs text-slate-500">
            {isAdmin ? '实时健康监控、通道插件热拔插、全量参数热配置与宿主日志' : '实时运行状态概览（只读）'}
          </p>
        </div>

        <div className="flex items-center gap-2">
          {isAdmin && (
            <div className="mio-glass flex items-center gap-1 rounded-2xl p-1 text-xs">
              {[
                { id: 'overview', label: '概览与通道' },
                { id: 'config', label: '热配置' },
                { id: 'deliveries', label: '投递账本' },
                { id: 'logs', label: '实时日志' },
              ].map((t) => (
                <button
                  key={t.id}
                  type="button"
                  onClick={() => setSubTab(t.id as typeof subTab)}
                  className={`cursor-pointer rounded-xl px-3 py-1.5 font-semibold transition ${
                    subTab === t.id
                      ? 'bg-gradient-to-r from-blue-600 to-blue-500 text-white shadow-sm'
                      : 'text-blue-950/70 hover:bg-white/80'
                  }`}
                >
                  {t.label}
                </button>
              ))}
            </div>
          )}
          <button
            type="button"
            onClick={() => {
              if (subTab === 'overview') loadOverview();
              if (subTab === 'config') loadConfig();
              if (subTab === 'deliveries') loadDeliveries();
              if (subTab === 'logs') loadLogs();
            }}
            className="cursor-pointer rounded-xl bg-white p-2 text-blue-700 shadow-xs ring-1 ring-blue-200 hover:bg-blue-50"
            title="刷新"
          >
            <RefreshCw className={`h-4 w-4 ${loading ? 'animate-spin' : ''}`} />
          </button>
        </div>
      </div>

      {/* 内容区 */}
      <div className="min-h-0 flex-1 overflow-y-auto pr-0.5">
        {subTab === 'overview' && status && (
          <div className="space-y-4">
            {/* 顶部 Bento 指标卡 */}
            <div className="grid gap-3 md:grid-cols-2 xl:grid-cols-4">
              <div className="mio-card rounded-2xl p-4">
                <div className="flex items-center justify-between text-xs font-semibold text-slate-500">
                  <span>宿主进程</span>
                  <Server className="h-4 w-4 text-blue-500" />
                </div>
                <div className="mt-2 text-xl font-bold tabular-nums text-blue-950">
                  {formatDuration(status.host.uptime_sec)}
                </div>
                <div className="mt-2 flex flex-wrap gap-1.5 text-[11px] text-slate-500">
                  <span className="rounded bg-blue-50 px-1.5 py-0.5 font-mono text-blue-700">
                    v{status.host.version}
                  </span>
                  <span>{status.host.platform}</span>
                  <span>PID {status.host.pid}</span>
                  <span>{status.host.memory_mib} MiB</span>
                  <span>.NET {status.host.dotnet_version}</span>
                </div>
              </div>

              <div className="mio-card rounded-2xl p-4">
                <div className="flex items-center justify-between text-xs font-semibold text-slate-500">
                  <span>模型内核</span>
                  <Cpu className="h-4 w-4 text-indigo-500" />
                </div>
                <div className="mt-2 flex items-center gap-2">
                  <span className="text-xl font-bold text-blue-950">{status.engine.name}</span>
                  <span
                    className={`rounded-full px-2 py-0.5 text-[10px] font-bold ${
                      status.engine.ready ? 'bg-emerald-50 text-emerald-700' : 'bg-rose-50 text-rose-700'
                    }`}
                  >
                    {status.engine.ready ? '就绪' : '未就绪'}
                  </span>
                </div>
                <div className="mt-2 text-[11px] text-slate-500">
                  阶段：<span className="font-mono font-semibold text-blue-900">{status.engine.stage}</span> · 活跃域{' '}
                  <span className="font-mono">{status.engine.active_scopes}</span>
                </div>
              </div>

              <div className="mio-card rounded-2xl p-4">
                <div className="flex items-center justify-between text-xs font-semibold text-slate-500">
                  <span>实时队列</span>
                  <BarChart3 className="h-4 w-4 text-emerald-500" />
                </div>
                <div className="mt-2 grid grid-cols-2 gap-2 text-xs">
                  <div className="rounded-xl bg-blue-50/60 px-2.5 py-1.5">
                    <div className="text-[10px] text-slate-500">排队消息</div>
                    <div className="font-mono text-base font-bold text-blue-950">{status.queues.queued_messages}</div>
                  </div>
                  <div className="rounded-xl bg-blue-50/60 px-2.5 py-1.5">
                    <div className="text-[10px] text-slate-500">待投递</div>
                    <div className="font-mono text-base font-bold text-blue-950">{status.queues.pending_deliveries}</div>
                  </div>
                </div>
              </div>

              <div className={`mio-card rounded-2xl p-4 ${storageWarn ? 'border-amber-300 bg-amber-50/50' : ''}`}>
                <div className="flex items-center justify-between text-xs font-semibold text-slate-500">
                  <span>本地存储</span>
                  <HardDrive className={`h-4 w-4 ${storageWarn ? 'text-amber-500' : 'text-sky-500'}`} />
                </div>
                <div className="mt-2 text-xl font-bold tabular-nums text-blue-950">
                  {formatBytes(status.storage.db_bytes + status.storage.attachments_bytes)}
                </div>
                <div className="mt-1.5 flex items-center justify-between text-[11px] text-slate-500">
                  <span>DB {formatBytes(status.storage.db_bytes)}</span>
                  <span>附件 {formatBytes(status.storage.attachments_bytes)}</span>
                </div>
                {storageWarn && (
                  <div className="mt-1.5 inline-flex items-center gap-1 text-[10px] font-bold text-amber-700">
                    <AlertTriangle className="h-3 w-3" />
                    附件空间已超过预警阈值
                  </div>
                )}
              </div>
            </div>

            {/* 今日调用分类统计（严格区分各项用途） */}
            <div className="mio-card rounded-2xl p-4 sm:p-5">
              <div className="mb-3 flex items-center justify-between">
                <h3 className="text-xs font-bold text-blue-950">
                  今日调用分类统计 ({status.usage_today.day_key})
                </h3>
              </div>
              <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-5">
                <div className="rounded-2xl bg-blue-50/55 p-3">
                  <div className="text-[11px] text-slate-500">对话调用</div>
                  <div className="mt-1 font-mono text-2xl font-bold text-blue-950">
                    {status.usage_today.chat_calls}
                  </div>
                </div>
                <div className="rounded-2xl bg-emerald-50/55 p-3">
                  <div className="text-[11px] text-slate-500">记忆整理</div>
                  <div className="mt-1 font-mono text-2xl font-bold text-emerald-900">
                    {status.usage_today.memory_consolidation_calls}
                    <span className="text-xs font-normal text-emerald-700/70">
                      {' '}
                      / {status.usage_today.memory_consolidation_cap}
                    </span>
                  </div>
                </div>
                <div className="rounded-2xl bg-indigo-50/55 p-3">
                  <div className="text-[11px] text-slate-500">自主活动</div>
                  <div className="mt-1 font-mono text-2xl font-bold text-indigo-900">
                    {status.usage_today.initiative_calls}
                  </div>
                </div>
                <div className="rounded-2xl bg-amber-50/55 p-3">
                  <div className="text-[11px] text-slate-500">定时提醒</div>
                  <div className="mt-1 font-mono text-2xl font-bold text-amber-900">
                    {status.usage_today.reminder_calls}
                  </div>
                </div>
                <div className="rounded-2xl bg-rose-50/55 p-3">
                  <div className="text-[11px] text-slate-500">访客共享池</div>
                  <div className="mt-1 font-mono text-2xl font-bold text-rose-900">
                    {status.usage_today.guest_shared_used}
                    <span className="text-xs font-normal text-rose-700/70">
                      {' '}
                      / {status.usage_today.guest_shared_cap}
                    </span>
                  </div>
                </div>
              </div>
            </div>

            {/* 通道与插件卡片 */}
            <div className="mio-card rounded-2xl p-4 sm:p-5">
              <div className="mb-3 flex items-center justify-between">
                <h3 className="flex items-center gap-1.5 text-xs font-bold text-blue-950">
                  <Plug className="h-4 w-4 text-blue-600" />
                  独立通道插件 ({channels.length})
                </h3>
                <span className="text-[11px] text-slate-400">可随时热启停，停用不影响核心运行</span>
              </div>
              {channels.length === 0 ? (
                <p className="py-6 text-center text-xs text-slate-400">未加载外部通道插件</p>
              ) : (
                <div className="grid gap-3 md:grid-cols-2">
                  {channels.map((ch) => (
                    <div
                      key={ch.channel_id}
                      className="flex flex-col justify-between rounded-2xl border border-blue-100 bg-blue-50/25 p-4"
                    >
                      <div className="flex items-start justify-between gap-2">
                        <div>
                          <div className="flex items-center gap-2">
                            <span className="text-sm font-bold text-blue-950">{ch.display_name}</span>
                            <span
                              className={`rounded-full px-2 py-0.5 text-[10px] font-semibold ${
                                ch.state === 'connected'
                                  ? 'bg-emerald-50 text-emerald-700'
                                  : ch.state === 'reconnecting'
                                    ? 'bg-amber-50 text-amber-700'
                                    : 'bg-slate-100 text-slate-500'
                              }`}
                            >
                              {ch.state}
                            </span>
                          </div>
                          <p className="mt-1 text-xs text-slate-500">{ch.detail || ch.channel_id}</p>
                          {ch.last_error && (
                            <p className="mt-1 text-[11px] text-rose-600">最近错误：{ch.last_error}</p>
                          )}
                        </div>

                        {isAdmin && (
                          <div className="flex items-center gap-1.5">
                            <button
                              type="button"
                              disabled={!ch.enabled || busyAction === `rec:${ch.channel_id}`}
                              onClick={() => reconnectChannel(ch)}
                              className="cursor-pointer rounded-xl bg-white px-2.5 py-1.5 text-[11px] font-semibold text-blue-700 ring-1 ring-blue-200 hover:bg-blue-50 disabled:opacity-40"
                            >
                              重连
                            </button>
                            <button
                              type="button"
                              disabled={busyAction === `ch:${ch.channel_id}`}
                              onClick={() => toggleChannel(ch)}
                              className={`cursor-pointer rounded-xl px-3 py-1.5 text-[11px] font-semibold transition ${
                                ch.enabled
                                  ? 'bg-rose-50 text-rose-700 ring-1 ring-rose-200 hover:bg-rose-100'
                                  : 'bg-emerald-600 text-white hover:bg-emerald-700'
                              }`}
                            >
                              {ch.enabled ? '停用' : '启用'}
                            </button>
                          </div>
                        )}
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </div>

            {/* 管理员运维动作 */}
            {isAdmin && (
              <div className="mio-card flex flex-wrap items-center justify-between gap-3 rounded-2xl p-4">
                <div>
                  <div className="text-xs font-bold text-blue-950">宿主与内核运维</div>
                  <div className="text-[11px] text-slate-500">
                    重建模型内核会话或触发宿主优雅重启（退出码 75）
                  </div>
                </div>
                <div className="flex items-center gap-2">
                  <button
                    type="button"
                    disabled={busyAction === 'kernel'}
                    onClick={restartKernel}
                    className="inline-flex cursor-pointer items-center gap-1.5 rounded-xl border border-blue-200 bg-white px-3.5 py-2 text-xs font-semibold text-blue-800 hover:bg-blue-50 disabled:opacity-50"
                  >
                    <RotateCcw className="h-3.5 w-3.5" />
                    重启模型内核
                  </button>
                  <button
                    type="button"
                    disabled={busyAction === 'host'}
                    onClick={restartHost}
                    className="inline-flex cursor-pointer items-center gap-1.5 rounded-xl bg-rose-600 px-3.5 py-2 text-xs font-semibold text-white shadow-sm hover:bg-rose-700 disabled:opacity-50"
                  >
                    <Power className="h-3.5 w-3.5" />
                    优雅重启宿主
                  </button>
                </div>
              </div>
            )}
          </div>
        )}

        {/* 全量热配置面板 */}
        {subTab === 'config' && isAdmin && (
          <div className="space-y-4">
            {!config ? (
              <div className="py-16 text-center text-blue-500">
                <Loader2 className="mx-auto h-6 w-6 animate-spin" />
              </div>
            ) : (
              <>
                <div className="grid gap-4 lg:grid-cols-2">
                  {/* 自主活动 */}
                  <div className="mio-card space-y-3 rounded-2xl p-4 text-xs">
                    <div className="flex items-center justify-between border-b border-blue-100 pb-2">
                      <span className="font-bold text-blue-950">自主活动节律 (Initiative)</span>
                      <label className="flex cursor-pointer items-center gap-1.5 font-semibold text-blue-700">
                        <input
                          type="checkbox"
                          checked={config.initiative.enabled}
                          onChange={(e) =>
                            setConfig({ ...config, initiative: { ...config.initiative, enabled: e.target.checked } })
                          }
                          className="accent-blue-600"
                        />
                        启用自主活动
                      </label>
                    </div>
                    <div className="grid grid-cols-2 gap-3">
                      <Field label="活跃开始">
                        <input
                          type="time"
                          value={config.initiative.active_start}
                          onChange={(e) =>
                            setConfig({ ...config, initiative: { ...config.initiative, active_start: e.target.value } })
                          }
                          className="mio-input"
                        />
                      </Field>
                      <Field label="活跃结束">
                        <input
                          type="time"
                          value={config.initiative.active_end}
                          onChange={(e) =>
                            setConfig({ ...config, initiative: { ...config.initiative, active_end: e.target.value } })
                          }
                          className="mio-input"
                        />
                      </Field>
                      <Field label="最小间隔 (分钟)">
                        <input
                          type="number"
                          value={config.initiative.min_interval_minutes}
                          onChange={(e) =>
                            setConfig({
                              ...config,
                              initiative: { ...config.initiative, min_interval_minutes: Number(e.target.value) },
                            })
                          }
                          className="mio-input"
                        />
                      </Field>
                      <Field label="最大间隔 (分钟)">
                        <input
                          type="number"
                          value={config.initiative.max_interval_minutes}
                          onChange={(e) =>
                            setConfig({
                              ...config,
                              initiative: { ...config.initiative, max_interval_minutes: Number(e.target.value) },
                            })
                          }
                          className="mio-input"
                        />
                      </Field>
                      <Field label="最小空闲 (分钟)">
                        <input
                          type="number"
                          value={config.initiative.min_idle_minutes}
                          onChange={(e) =>
                            setConfig({
                              ...config,
                              initiative: { ...config.initiative, min_idle_minutes: Number(e.target.value) },
                            })
                          }
                          className="mio-input"
                        />
                      </Field>
                      <Field label="未回复软上限">
                        <input
                          type="number"
                          value={config.initiative.unreplied_soft_limit}
                          onChange={(e) =>
                            setConfig({
                              ...config,
                              initiative: { ...config.initiative, unreplied_soft_limit: Number(e.target.value) },
                            })
                          }
                          className="mio-input"
                        />
                      </Field>
                    </div>
                    <p className="rounded-xl bg-blue-50/70 px-3 py-2 leading-relaxed text-[11px] text-blue-900/80">
                      强制谷价约束：自动节律唤醒仅在 DeepSeek 谷价时段（北京时间）且同时处于上方活跃时段内触发；工作日 08:45–12:00、13:45–18:00（已于谷变峰前预留 15 分钟）暂停自动唤醒，周末全天谷价。手动触发与定时提醒不受限制。
                    </p>
                  </div>

                  {/* 记忆整理 */}
                  <div className="mio-card space-y-3 rounded-2xl p-4 text-xs">
                    <div className="flex items-center justify-between border-b border-blue-100 pb-2">
                      <span className="font-bold text-blue-950">记忆衰减与整理 (Memory)</span>
                      <label className="flex cursor-pointer items-center gap-1.5 font-semibold text-blue-700">
                        <input
                          type="checkbox"
                          checked={config.memory.consolidation_enabled}
                          onChange={(e) =>
                            setConfig({
                              ...config,
                              memory: { ...config.memory, consolidation_enabled: e.target.checked },
                            })
                          }
                          className="accent-blue-600"
                        />
                        自动整理
                      </label>
                    </div>
                    <div className="grid grid-cols-2 gap-3">
                      <Field label="空闲触发秒数">
                        <input
                          type="number"
                          value={config.memory.idle_seconds}
                          onChange={(e) =>
                            setConfig({ ...config, memory: { ...config.memory, idle_seconds: Number(e.target.value) } })
                          }
                          className="mio-input"
                        />
                      </Field>
                      <Field label="每日整理上限">
                        <input
                          type="number"
                          value={config.memory.daily_consolidation_cap}
                          onChange={(e) =>
                            setConfig({
                              ...config,
                              memory: { ...config.memory, daily_consolidation_cap: Number(e.target.value) },
                            })
                          }
                          className="mio-input"
                        />
                      </Field>
                      <Field label="Vivid 清晰度阈值">
                        <input
                          type="number"
                          step="0.05"
                          value={config.memory.vivid_threshold}
                          onChange={(e) =>
                            setConfig({
                              ...config,
                              memory: { ...config.memory, vivid_threshold: Number(e.target.value) },
                            })
                          }
                          className="mio-input"
                        />
                      </Field>
                      <Field label="Hazy 清晰度阈值">
                        <input
                          type="number"
                          step="0.05"
                          value={config.memory.hazy_threshold}
                          onChange={(e) =>
                            setConfig({
                              ...config,
                              memory: { ...config.memory, hazy_threshold: Number(e.target.value) },
                            })
                          }
                          className="mio-input"
                        />
                      </Field>
                    </div>
                  </div>

                  {/* 聊天、额度、存储 */}
                  <div className="mio-card space-y-3 rounded-2xl p-4 text-xs">
                    <div className="border-b border-blue-100 pb-2 font-bold text-blue-950">
                      对话防抖、访客额度与存储
                    </div>
                    <div className="grid grid-cols-2 gap-3">
                      <Field label="合并防抖 (ms)">
                        <input
                          type="number"
                          value={config.chat.debounce_ms}
                          onChange={(e) =>
                            setConfig({ ...config, chat: { ...config.chat, debounce_ms: Number(e.target.value) } })
                          }
                          className="mio-input"
                        />
                      </Field>
                      <Field label="最近上下文窗口数">
                        <input
                          type="number"
                          value={config.chat.recent_window_size}
                          onChange={(e) =>
                            setConfig({
                              ...config,
                              chat: { ...config.chat, recent_window_size: Number(e.target.value) },
                            })
                          }
                          className="mio-input"
                        />
                      </Field>
                      <Field label="访客单人日额度">
                        <input
                          type="number"
                          value={config.quotas.guest_per_person_daily}
                          onChange={(e) =>
                            setConfig({
                              ...config,
                              quotas: { ...config.quotas, guest_per_person_daily: Number(e.target.value) },
                            })
                          }
                          className="mio-input"
                        />
                      </Field>
                      <Field label="访客共享池日上限">
                        <input
                          type="number"
                          value={config.quotas.guest_shared_pool_daily}
                          onChange={(e) =>
                            setConfig({
                              ...config,
                              quotas: { ...config.quotas, guest_shared_pool_daily: Number(e.target.value) },
                            })
                          }
                          className="mio-input"
                        />
                      </Field>
                      <Field label="附件预警阈值 (MiB)">
                        <input
                          type="number"
                          value={config.storage.attachments_warn_mib}
                          onChange={(e) =>
                            setConfig({
                              ...config,
                              storage: { ...config.storage, attachments_warn_mib: Number(e.target.value) },
                            })
                          }
                          className="mio-input"
                        />
                      </Field>
                      <Field label="外部缓存保留 (天)">
                        <input
                          type="number"
                          value={config.storage.external_cache_days}
                          onChange={(e) =>
                            setConfig({
                              ...config,
                              storage: { ...config.storage, external_cache_days: Number(e.target.value) },
                            })
                          }
                          className="mio-input"
                        />
                      </Field>
                    </div>
                  </div>

                  {/* 工具插件开关 */}
                  <div className="mio-card space-y-3 rounded-2xl p-4 text-xs">
                    <div className="border-b border-blue-100 pb-2 font-bold text-blue-950">
                      实用工具插件开关 (Plugins)
                    </div>
                    <div className="grid grid-cols-2 gap-3 pt-1">
                      {(
                        [
                          ['web_search', '网页搜索 (web_search)'],
                          ['python_exec', 'Python 执行 (python_exec)'],
                          ['documents', '文档读写 (documents)'],
                          ['shell_exec', '本机命令 (shell_exec)'],
                        ] as const
                      ).map(([key, label]) => (
                        <label
                          key={key}
                          className="flex cursor-pointer items-center justify-between rounded-xl border border-blue-100 bg-blue-50/35 px-3 py-2.5 font-semibold text-blue-950"
                        >
                          <span>{label}</span>
                          <input
                            type="checkbox"
                            checked={config.plugins[key]}
                            onChange={(e) =>
                              setConfig({
                                ...config,
                                plugins: { ...config.plugins, [key]: e.target.checked },
                              })
                            }
                            className="h-4 w-4 accent-blue-600"
                          />
                        </label>
                      ))}
                    </div>
                  </div>
                </div>

                <div className="flex justify-end">
                  <button
                    type="button"
                    disabled={savingConfig}
                    onClick={saveConfig}
                    className="inline-flex cursor-pointer items-center gap-2 rounded-2xl bg-gradient-to-r from-blue-600 to-blue-500 px-6 py-2.5 text-xs font-bold text-white shadow-lg shadow-blue-600/20 hover:from-blue-700 hover:to-blue-600 disabled:opacity-50"
                  >
                    {savingConfig ? <Loader2 className="h-4 w-4 animate-spin" /> : <Save className="h-4 w-4" />}
                    保存配置并立即生效
                  </button>
                </div>
              </>
            )}
          </div>
        )}

        {/* 投递账本 */}
        {subTab === 'deliveries' && isAdmin && (
          <div className="mio-card overflow-hidden rounded-2xl">
            <div className="border-b border-blue-100 px-4 py-3 text-xs font-bold text-blue-950">
              外部通道投递账本 ({deliveries.length})
            </div>
            {deliveries.length === 0 ? (
              <div className="py-16 text-center text-xs text-slate-400">暂无投递记录</div>
            ) : (
              <div className="divide-y divide-blue-50">
                {deliveries.map((d) => (
                  <div key={d.delivery_id} className="flex flex-wrap items-center justify-between gap-2 px-4 py-3 text-xs">
                    <div className="space-y-0.5">
                      <div className="flex items-center gap-2">
                        <span className="rounded bg-blue-50 px-1.5 py-0.5 font-semibold text-blue-700">
                          {channelLabel(d.channel_type)}
                        </span>
                        <span
                          className={`rounded-full px-2 py-0.5 text-[10px] font-semibold ${
                            d.status === 'accepted'
                              ? 'bg-emerald-50 text-emerald-700'
                              : d.status === 'failed'
                                ? 'bg-rose-50 text-rose-700'
                                : 'bg-amber-50 text-amber-700'
                          }`}
                        >
                          {d.status}
                        </span>
                        <span className="text-slate-600">{d.meaning || d.target_address || d.delivery_id}</span>
                      </div>
                      {d.error_message && <div className="text-[11px] text-rose-600">{d.error_message}</div>}
                    </div>
                    <div className="flex items-center gap-2">
                      <span className="font-mono text-[10px] text-slate-400">{formatTime(d.updated_at, true)}</span>
                      {(d.status === 'failed' || d.status === 'queued') && (
                        <button
                          type="button"
                          disabled={busyAction === `del:${d.delivery_id}`}
                          onClick={() => retryDelivery(d.delivery_id)}
                          className="inline-flex cursor-pointer items-center gap-1 rounded-lg bg-blue-600 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-blue-700 disabled:opacity-50"
                        >
                          <Send className="h-3 w-3" />
                          重试
                        </button>
                      )}
                    </div>
                  </div>
                ))}
              </div>
            )}
          </div>
        )}

        {/* 宿主日志 */}
        {subTab === 'logs' && isAdmin && (
          <div className="mio-card flex h-[calc(100vh-12rem)] flex-col overflow-hidden rounded-2xl">
            <div className="flex items-center justify-between gap-2 border-b border-blue-100 px-4 py-2.5">
              <span className="inline-flex items-center gap-1.5 text-xs font-bold text-blue-950">
                <Terminal className="h-4 w-4 text-blue-600" />
                宿主运行日志 (最近 {logs.length} 行)
              </span>
              <input
                type="text"
                value={logFilter}
                onChange={(e) => setLogFilter(e.target.value)}
                placeholder="过滤关键字..."
                className="w-48 rounded-xl border border-blue-200 bg-white px-2.5 py-1 text-xs outline-none focus:border-blue-400"
              />
            </div>
            <pre className="min-h-0 flex-1 overflow-auto bg-slate-950 p-4 font-mono text-[11px] leading-relaxed text-sky-100">
              {logs
                .filter((line) => !logFilter.trim() || line.toLowerCase().includes(logFilter.toLowerCase()))
                .join('\n') || '暂无日志输出'}
            </pre>
          </div>
        )}
      </div>
    </div>
  );
};

const Field: React.FC<{ label: string; children: React.ReactNode }> = ({ label, children }) => (
  <label className="block">
    <span className="mb-1 block text-[11px] font-semibold text-slate-600">{label}</span>
    {children}
  </label>
);
