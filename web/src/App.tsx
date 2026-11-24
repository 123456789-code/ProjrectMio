import React, { useCallback, useEffect, useState } from 'react';
import { Loader2 } from 'lucide-react';
import { api, ApiError, setUnauthorizedHandler } from './lib/api';
import { mioSocket, type WsStatus } from './lib/ws';
import { ToastProvider, useToast } from './components/Toast';
import { LoginView } from './components/LoginView';
import { Shell, type NavTab } from './components/Shell';
import { ApprovalPopup } from './components/ApprovalPopup';
import { ChatView } from './views/ChatView';
import { ObservatoryView } from './views/ObservatoryView';
import { ApprovalsView } from './views/ApprovalsView';
import { SystemView } from './views/SystemView';
import { AdminView } from './views/AdminView';
import type {
  ActiveAutoApprovalSummary,
  ApprovalItem,
  MeProfile,
  MioState,
  MioUnsentEvent,
  UserRole,
} from './types/api';

function allowedTabs(role: UserRole): NavTab[] {
  if (role === 'root') return ['observatory', 'approvals', 'system', 'admin'];
  if (role === 'owner') return ['chat', 'observatory', 'approvals', 'system'];
  if (role === 'trusted') return ['chat', 'system'];
  return ['chat'];
}

function readHashTab(role: UserRole): NavTab {
  const allowed = allowedTabs(role);
  const raw = window.location.hash.replace(/^#\/?/, '').split('/')[0] as NavTab;
  return allowed.includes(raw) ? raw : allowed[0];
}

const AppInner: React.FC = () => {
  const toast = useToast();

  const [booting, setBooting] = useState(true);
  const [me, setMe] = useState<MeProfile | null>(null);
  const [activeTab, setActiveTab] = useState<NavTab>('chat');

  const [wsStatus, setWsStatus] = useState<WsStatus>('disconnected');
  const [mioState, setMioState] = useState<MioState>('idle');
  const [mioDetail, setMioDetail] = useState<string | null>(null);
  const [unsentEvent, setUnsentEvent] = useState<MioUnsentEvent | null>(null);

  const [unreadApprovals, setUnreadApprovals] = useState(0);
  const [popupApprovals, setPopupApprovals] = useState<ApprovalItem[]>([]);
  const [autoWindow, setAutoWindow] = useState<ActiveAutoApprovalSummary | null>(null);

  const [focusTraceId, setFocusTraceId] = useState<string | null>(null);

  const syncMe = useCallback(async () => {
    try {
      const profile = await api.me();
      setMe(profile);
      setUnreadApprovals(profile.unread_approvals || 0);
      setAutoWindow(profile.active_auto_approval || null);
      setActiveTab((prev) => {
        const allowed = allowedTabs(profile.role);
        return allowed.includes(prev) ? prev : readHashTab(profile.role);
      });
      return profile;
    } catch {
      setMe(null);
      return null;
    }
  }, []);

  useEffect(() => {
    setUnauthorizedHandler(() => {
      mioSocket.disconnect();
      setMe(null);
    });
    syncMe().finally(() => setBooting(false));
    return () => setUnauthorizedHandler(null);
  }, [syncMe]);

  // Hash 同步
  const handleTabChange = useCallback((tab: NavTab) => {
    setActiveTab(tab);
    if (window.location.hash !== `#/${tab}`) {
      window.location.hash = `#/${tab}`;
    }
  }, []);

  useEffect(() => {
    if (!me) return;
    const onHash = () => setActiveTab(readHashTab(me.role));
    window.addEventListener('hashchange', onHash);
    return () => window.removeEventListener('hashchange', onHash);
  }, [me]);

  // 登录后连接 WebSocket 并订阅全局实时事件
  useEffect(() => {
    if (!me) {
      mioSocket.disconnect();
      return;
    }
    mioSocket.connect();

    const offStatus = mioSocket.onStatus(setWsStatus);
    const offEvent = mioSocket.onEvent((env) => {
      if (env.event === 'hello') {
        if (typeof env.data.unread_approvals === 'number') {
          setUnreadApprovals(env.data.unread_approvals);
        }
      } else if (env.event === 'mio.status') {
        const st = (env.data.state as MioState) || 'idle';
        setMioState(st);
        setMioDetail(st === 'idle' ? null : (env.data.detail as string) || null);
      } else if (env.event === 'mio.unsent') {
        setUnsentEvent({
          conversation_id: String(env.data.conversation_id || ''),
          trace_id: String(env.data.trace_id || ''),
          trigger_kind: String(env.data.trigger_kind || 'chat'),
          stop_reason: env.data.stop_reason ? String(env.data.stop_reason) : undefined,
          text: String(env.data.text || ''),
          preview: String(env.data.preview || ''),
          length: Number(env.data.length || 0),
          timestamp: env.timestamp,
        });
      } else if (env.event === 'approval.requested') {
        const appr = env.data as unknown as ApprovalItem;
        if (appr?.approval_id) {
          setPopupApprovals((prev) =>
            prev.some((x) => x.approval_id === appr.approval_id) ? prev : [appr, ...prev],
          );
          setUnreadApprovals((n) => n + 1);
        }
      } else if (env.event === 'approval.resolved') {
        const id = String(env.data.approval_id || '');
        if (id) {
          setPopupApprovals((prev) => prev.filter((x) => x.approval_id !== id));
          setUnreadApprovals((n) => Math.max(0, n - 1));
        }
      } else if (env.event === 'auto_approval.updated') {
        setAutoWindow((env.data.active_window as ActiveAutoApprovalSummary | null) || null);
      }
    });

    const offReconnect = mioSocket.onReconnect(() => {
      syncMe();
    });

    return () => {
      offStatus();
      offEvent();
      offReconnect();
    };
  }, [me, syncMe]);

  const handleLogout = async () => {
    try {
      await api.logout();
    } catch {
      // ignore
    }
    mioSocket.disconnect();
    setMe(null);
    setPopupApprovals([]);
    setUnsentEvent(null);
  };

  const handleInspectTrace = (traceId: string) => {
    setFocusTraceId(traceId);
    handleTabChange('observatory');
  };

  const handleResolvePopup = async (approvalId: string, decision: 'approve' | 'deny') => {
    try {
      await api.resolveApproval(approvalId, decision);
      setPopupApprovals((prev) => prev.filter((x) => x.approval_id !== approvalId));
      setUnreadApprovals((n) => Math.max(0, n - 1));
      toast.push(decision === 'approve' ? '已批准该工具执行' : '已拒绝该工具执行', 'success');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '审批失败', 'error');
    }
  };

  if (booting) {
    return (
      <div className="mio-canvas-bg flex h-full w-full flex-col items-center justify-center gap-3">
        <img
          src="./assets/mio-avatar.jpg"
          alt="御坂澪"
          className="h-16 w-16 rounded-3xl object-cover shadow-lg ring-2 ring-white"
        />
        <div className="flex items-center gap-2 text-xs font-medium text-blue-900/70">
          <Loader2 className="h-4 w-4 animate-spin text-blue-600" />
          正在唤醒御坂澪工作台...
        </div>
      </div>
    );
  }

  if (!me) {
    return (
      <LoginView
        onLoggedIn={(profile) => {
          setMe(profile);
          setUnreadApprovals(profile.unread_approvals || 0);
          setAutoWindow(profile.active_auto_approval || null);
          handleTabChange(readHashTab(profile.role));
        }}
      />
    );
  }

  return (
    <>
      <Shell
        me={me}
        activeTab={activeTab}
        onTabChange={handleTabChange}
        wsStatus={wsStatus}
        mioState={mioState}
        mioDetail={mioDetail}
        unreadApprovals={unreadApprovals}
        autoWindow={autoWindow}
        onLogout={handleLogout}
      >
        {activeTab === 'chat' && (
          <ChatView
            me={me}
            mioState={mioState}
            mioDetail={mioDetail}
            unsentEvent={unsentEvent}
            onDismissUnsent={() => setUnsentEvent(null)}
            onInspectTrace={handleInspectTrace}
          />
        )}
        {activeTab === 'observatory' && (
          <ObservatoryView
            focusTraceId={focusTraceId}
            onClearFocusTrace={() => setFocusTraceId(null)}
            onInspectTrace={handleInspectTrace}
          />
        )}
        {activeTab === 'approvals' && (
          <ApprovalsView
            autoWindow={autoWindow}
            onAutoWindowChanged={setAutoWindow}
            onResolved={(id) => {
              setPopupApprovals((prev) => prev.filter((x) => x.approval_id !== id));
              setUnreadApprovals((n) => Math.max(0, n - 1));
            }}
          />
        )}
        {activeTab === 'system' && <SystemView me={me} />}
        {activeTab === 'admin' && me.role === 'root' && <AdminView />}
      </Shell>

      <ApprovalPopup
        items={popupApprovals}
        onResolve={handleResolvePopup}
        onDismiss={(id) => setPopupApprovals((prev) => prev.filter((x) => x.approval_id !== id))}
        onOpenCenter={() => handleTabChange('approvals')}
      />
    </>
  );
};

export const App: React.FC = () => (
  <ToastProvider>
    <AppInner />
  </ToastProvider>
);

export default App;
