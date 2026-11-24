import React, { useEffect, useState } from 'react';
import {
  MessageCircle,
  Telescope,
  ShieldCheck,
  SlidersHorizontal,
  Users,
  LogOut,
  Wifi,
  WifiOff,
  Loader2,
  Zap,
} from 'lucide-react';
import type { ActiveAutoApprovalSummary, MeProfile, MioState } from '../types/api';
import type { WsStatus } from '../lib/ws';
import { formatCountdown } from '../lib/format';

export type NavTab = 'chat' | 'observatory' | 'approvals' | 'system' | 'admin';

interface ShellProps {
  me: MeProfile;
  activeTab: NavTab;
  onTabChange: (tab: NavTab) => void;
  wsStatus: WsStatus;
  mioState: MioState;
  mioDetail: string | null;
  unreadApprovals: number;
  autoWindow: ActiveAutoApprovalSummary | null;
  onLogout: () => void;
  children: React.ReactNode;
}

const ROLE_LABELS: Record<string, string> = {
  root: 'Root 管理员',
  owner: 'Owner 主人',
  trusted: '受信任成员',
  guest: '访客',
};

const MIO_STATE_META: Record<MioState, { label: string; dot: string; ring: boolean }> = {
  idle: { label: '在线待命', dot: 'bg-emerald-400', ring: false },
  thinking: { label: '思考中', dot: 'bg-blue-500', ring: true },
  tool_running: { label: '调用工具中', dot: 'bg-indigo-500', ring: true },
  waiting_approval: { label: '等待审批', dot: 'bg-rose-500', ring: true },
  offline: { label: '离线', dot: 'bg-slate-400', ring: false },
};

export const Shell: React.FC<ShellProps> = ({
  me,
  activeTab,
  onTabChange,
  wsStatus,
  mioState,
  mioDetail,
  unreadApprovals,
  autoWindow,
  onLogout,
  children,
}) => {
  const [nowMs, setNowMs] = useState(() => Date.now());

  useEffect(() => {
    if (!autoWindow) return;
    const t = window.setInterval(() => setNowMs(Date.now()), 1000);
    return () => window.clearInterval(t);
  }, [autoWindow]);

  const isAdmin = me.role === 'owner' || me.role === 'root';
  const canSeeSystem = me.role === 'owner' || me.role === 'root' || me.role === 'trusted';
  const canSeeChat = me.role !== 'root';

  const navItems: { id: NavTab; label: string; icon: React.ReactNode; badge?: number }[] = [];
  if (canSeeChat) {
    navItems.push({ id: 'chat', label: '对话', icon: <MessageCircle className="h-[18px] w-[18px]" /> });
  }
  if (isAdmin) {
    navItems.push({ id: 'observatory', label: '观测台', icon: <Telescope className="h-[18px] w-[18px]" /> });
    navItems.push({
      id: 'approvals',
      label: '审批中心',
      icon: <ShieldCheck className="h-[18px] w-[18px]" />,
      badge: unreadApprovals > 0 ? unreadApprovals : undefined,
    });
  }
  if (canSeeSystem) {
    navItems.push({ id: 'system', label: '系统', icon: <SlidersHorizontal className="h-[18px] w-[18px]" /> });
  }
  if (me.role === 'root') {
    navItems.push({ id: 'admin', label: '账号管理', icon: <Users className="h-[18px] w-[18px]" /> });
  }

  const stateMeta = MIO_STATE_META[mioState] || MIO_STATE_META.idle;
  const autoCd = autoWindow ? formatCountdown(autoWindow.expires_at, nowMs) : null;

  return (
    <div className="mio-canvas-bg flex h-full w-full flex-col overflow-hidden md:flex-row">
      {/* 桌面端左侧海洋玻璃导航栏 */}
      <aside className="mio-glass hidden w-60 shrink-0 flex-col justify-between border-r border-blue-200/50 p-4 md:flex">
        <div>
          {/* 品牌与御坂澪状态卡 */}
          <div className="flex items-center gap-3 rounded-2xl bg-gradient-to-br from-white/90 to-blue-50/80 p-3 shadow-sm ring-1 ring-blue-200/60">
            <div className="relative shrink-0">
              <img
                src="./assets/mio-avatar.jpg"
                alt="御坂澪"
                className="h-11 w-11 rounded-2xl object-cover shadow-sm ring-2 ring-white"
              />
              <span className="absolute -bottom-0.5 -right-0.5 flex h-3.5 w-3.5 items-center justify-center">
                {stateMeta.ring && (
                  <span className={`animate-mio-ring absolute inline-flex h-full w-full rounded-full ${stateMeta.dot}`} />
                )}
                <span className={`relative inline-flex h-2.5 w-2.5 rounded-full ring-2 ring-white ${stateMeta.dot}`} />
              </span>
            </div>
            <div className="min-w-0 flex-1">
              <div className="flex items-center gap-1.5">
                <span className="truncate text-sm font-bold text-blue-950">御坂澪</span>
                <span className="rounded-md bg-blue-100/80 px-1.5 py-0.5 text-[10px] font-semibold text-blue-700">
                  Mio
                </span>
              </div>
              <p className="truncate text-[11px] text-slate-500" title={mioDetail || stateMeta.label}>
                {mioDetail || stateMeta.label}
              </p>
            </div>
          </div>

          {/* 自动批准倒计时提示胶囊 */}
          {isAdmin && autoWindow && autoCd && !autoCd.expired && (
            <button
              type="button"
              onClick={() => onTabChange('approvals')}
              className="mt-3 flex w-full cursor-pointer items-center justify-between rounded-xl border border-amber-200 bg-amber-50/90 px-3 py-2 text-left text-xs text-amber-900 transition hover:bg-amber-100/80"
            >
              <span className="inline-flex items-center gap-1.5 font-semibold">
                <Zap className="h-3.5 w-3.5 text-amber-500" />
                自动批准生效中
              </span>
              <span className="font-mono font-bold tabular-nums text-amber-700">{autoCd.label}</span>
            </button>
          )}

          {/* 主导航菜单 */}
          <nav className="mt-5 space-y-1.5">
            {navItems.map((item) => {
              const active = activeTab === item.id;
              return (
                <button
                  key={item.id}
                  type="button"
                  onClick={() => onTabChange(item.id)}
                  className={`group flex w-full cursor-pointer items-center justify-between rounded-xl px-3.5 py-2.5 text-sm font-medium transition ${
                    active
                      ? 'bg-gradient-to-r from-blue-600 to-blue-500 text-white shadow-md shadow-blue-600/20'
                      : 'text-blue-950/75 hover:bg-white/80 hover:text-blue-950'
                  }`}
                >
                  <span className="flex items-center gap-2.5">
                    <span className={active ? 'text-white' : 'text-blue-500/80 group-hover:text-blue-600'}>
                      {item.icon}
                    </span>
                    {item.label}
                  </span>
                  {item.badge !== undefined && (
                    <span
                      className={`inline-flex min-w-5 items-center justify-center rounded-full px-1.5 py-0.5 text-[11px] font-bold tabular-nums ${
                        active ? 'bg-white/25 text-white' : 'bg-rose-500 text-white'
                      }`}
                    >
                      {item.badge}
                    </span>
                  )}
                </button>
              );
            })}
          </nav>
        </div>

        {/* 底部：连接态与当前账号 */}
        <div className="space-y-2.5">
          <div className="flex items-center justify-between rounded-xl bg-white/70 px-3 py-2 text-[11px] ring-1 ring-blue-100">
            <span className="flex items-center gap-1.5 font-medium text-slate-600">
              {wsStatus === 'connected' ? (
                <>
                  <Wifi className="h-3.5 w-3.5 text-emerald-500" />
                  实时链路正常
                </>
              ) : wsStatus === 'connecting' || wsStatus === 'reconnecting' ? (
                <>
                  <Loader2 className="h-3.5 w-3.5 animate-spin text-amber-500" />
                  正在重连...
                </>
              ) : (
                <>
                  <WifiOff className="h-3.5 w-3.5 text-rose-500" />
                  连接已断开
                </>
              )}
            </span>
          </div>

          <div className="flex items-center justify-between rounded-2xl bg-white/80 p-2.5 ring-1 ring-blue-100/90">
            <div className="min-w-0">
              <div className="truncate text-xs font-bold text-blue-950">
                {me.display_name || me.username}
              </div>
              <div className="truncate text-[10px] text-slate-500">
                {ROLE_LABELS[me.role] || me.role}
              </div>
            </div>
            <button
              type="button"
              onClick={onLogout}
              title="退出登录"
              className="cursor-pointer rounded-xl p-2 text-slate-400 transition hover:bg-rose-50 hover:text-rose-600"
            >
              <LogOut className="h-4 w-4" />
            </button>
          </div>
        </div>
      </aside>

      {/* 移动端顶部紧凑状态栏 */}
      <header className="mio-glass flex shrink-0 items-center justify-between border-b border-blue-200/50 px-3.5 py-2 md:hidden">
        <div className="flex items-center gap-2.5">
          <div className="relative">
            <img
              src="./assets/mio-avatar.png"
              alt="御坂澪"
              className="h-8 w-8 rounded-xl object-cover ring-1 ring-white"
            />
            <span
              className={`absolute -bottom-0.5 -right-0.5 h-2.5 w-2.5 rounded-full ring-2 ring-white ${stateMeta.dot}`}
            />
          </div>
          <div>
            <div className="text-xs font-bold text-blue-950">御坂澪</div>
            <div className="max-w-[160px] truncate text-[10px] text-slate-500">
              {mioDetail || stateMeta.label}
            </div>
          </div>
        </div>

        <div className="flex items-center gap-2">
          {wsStatus !== 'connected' && (
            <span className="inline-flex items-center gap-1 rounded-full bg-amber-50 px-2 py-0.5 text-[10px] font-medium text-amber-700 ring-1 ring-amber-200">
              <Loader2 className="h-3 w-3 animate-spin" />
              重连中
            </span>
          )}
          <button
            type="button"
            onClick={onLogout}
            className="rounded-lg p-1.5 text-slate-400 hover:bg-rose-50 hover:text-rose-600"
            aria-label="退出登录"
          >
            <LogOut className="h-4 w-4" />
          </button>
        </div>
      </header>

      {/* 主内容舞台 */}
      <main className="relative flex min-h-0 min-w-0 flex-1 flex-col overflow-hidden">
        {children}
      </main>

      {/* 移动端底部毛玻璃导航栏 */}
      <nav className="mio-glass-strong flex shrink-0 items-center justify-around border-t border-blue-200/60 px-2 py-1.5 pb-[max(0.375rem,env(safe-area-inset-bottom))] md:hidden">
        {navItems.map((item) => {
          const active = activeTab === item.id;
          return (
            <button
              key={item.id}
              type="button"
              onClick={() => onTabChange(item.id)}
              className={`relative flex flex-col items-center gap-0.5 rounded-xl px-3 py-1 text-[10px] font-semibold transition ${
                active ? 'text-blue-600' : 'text-slate-500'
              }`}
            >
              {item.icon}
              <span>{item.label}</span>
              {item.badge !== undefined && (
                <span className="absolute right-1 top-0.5 flex h-4 min-w-4 items-center justify-center rounded-full bg-rose-500 px-1 text-[9px] font-bold text-white">
                  {item.badge}
                </span>
              )}
            </button>
          );
        })}
      </nav>
    </div>
  );
};
