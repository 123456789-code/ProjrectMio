import React, { useCallback, useEffect, useState } from 'react';
import {
  Users,
  UserPlus,
  Link2,
  MessagesSquare,
  RefreshCw,
  Loader2,
  Trash2,
  Plus,
  X,
  Check,
  Shield,
} from 'lucide-react';
import { api, ApiError } from '../lib/api';
import { formatTime } from '../lib/format';
import { useToast } from '../components/Toast';
import type { AdminOverview, UserRole } from '../types/api';

export const AdminView: React.FC = () => {
  const toast = useToast();
  const [data, setData] = useState<AdminOverview | null>(null);
  const [tab, setTab] = useState<'accounts' | 'persons' | 'bindings' | 'groups'>('accounts');
  const [loading, setLoading] = useState(false);

  // 新建账号弹窗
  const [showNewAcc, setShowNewAcc] = useState(false);
  const [accForm, setAccForm] = useState({
    username: '',
    password: '',
    role: 'trusted' as UserRole,
    display_name: '',
    preferred_name: '',
  });

  // 新增绑定弹窗
  const [showNewBind, setShowNewBind] = useState(false);
  const [bindForm, setBindForm] = useState({
    person_id: '',
    channel_type: 'qq',
    channel_instance_id: 'qq-main',
    external_user_id: '',
  });

  // 新增群聊弹窗
  const [showNewGroup, setShowNewGroup] = useState(false);
  const [groupForm, setGroupForm] = useState({
    title: '',
    channel_type: 'qq',
    external_conversation_id: '',
    group_manager_person_id: '',
  });

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const res = await api.adminOverview();
      setData(res);
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '加载管理数据失败', 'error');
    } finally {
      setLoading(false);
    }
  }, [toast]);

  useEffect(() => {
    load();
  }, [load]);

  const createAccount = async () => {
    if (!accForm.username.trim() || accForm.password.length < 10 || !accForm.display_name.trim()) {
      toast.push('用户名、显示名必填，且密码至少 10 位', 'warning');
      return;
    }
    try {
      await api.createAccount({
        username: accForm.username.trim(),
        password: accForm.password,
        role: accForm.role,
        display_name: accForm.display_name.trim(),
        preferred_name: accForm.preferred_name.trim() || undefined,
      });
      toast.push(`已创建账号 ${accForm.username}`, 'success');
      setShowNewAcc(false);
      setAccForm({ username: '', password: '', role: 'trusted', display_name: '', preferred_name: '' });
      load();
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '创建账号失败', 'error');
    }
  };

  const toggleAccountDisabled = async (accountId: string, currentlyDisabled: boolean) => {
    try {
      await api.patchAccount(accountId, { disabled: !currentlyDisabled });
      toast.push(currentlyDisabled ? '已启用账号' : '已禁用账号并踢出旧会话', 'success');
      load();
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '操作失败', 'error');
    }
  };

  const resetPassword = async (accountId: string, username: string) => {
    const pw = window.prompt(`为账号「${username}」设置新密码（至少 10 位）：`);
    if (!pw) return;
    if (pw.length < 10) {
      toast.push('密码长度至少 10 位', 'warning');
      return;
    }
    try {
      await api.patchAccount(accountId, { password: pw });
      toast.push('密码已重置并踢出旧会话', 'success');
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '重置失败', 'error');
    }
  };

  const createBinding = async () => {
    if (!bindForm.person_id || !bindForm.external_user_id.trim()) {
      toast.push('请选择人物并填写外部用户 ID', 'warning');
      return;
    }
    try {
      await api.createBinding({
        ...bindForm,
        external_user_id: bindForm.external_user_id.trim(),
      });
      toast.push('已新增外部通道绑定', 'success');
      setShowNewBind(false);
      setBindForm({ person_id: '', channel_type: 'qq', channel_instance_id: 'qq-main', external_user_id: '' });
      load();
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '绑定失败', 'error');
    }
  };

  const revokeBinding = async (id: string) => {
    if (!window.confirm('确认软撤销该通道绑定？（历史消息归属仍会完整保留）')) return;
    try {
      await api.revokeBinding(id);
      toast.push('已撤销绑定', 'success');
      load();
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '撤销失败', 'error');
    }
  };

  const createGroup = async () => {
    if (!groupForm.title.trim() || !groupForm.external_conversation_id.trim()) {
      toast.push('请填写群聊名称和外部群号', 'warning');
      return;
    }
    try {
      await api.createGroup({
        title: groupForm.title.trim(),
        channel_type: groupForm.channel_type,
        external_conversation_id: groupForm.external_conversation_id.trim(),
        group_manager_person_id: groupForm.group_manager_person_id || null,
      });
      toast.push('已登记群聊', 'success');
      setShowNewGroup(false);
      setGroupForm({ title: '', channel_type: 'qq', external_conversation_id: '', group_manager_person_id: '' });
      load();
    } catch (err) {
      toast.push(err instanceof ApiError ? err.message : '登记群聊失败', 'error');
    }
  };

  const personName = (pid: string | null) =>
    data?.persons.find((p) => p.person_id === pid)?.display_name || pid || '—';

  return (
    <div className="flex h-full min-h-0 flex-col overflow-hidden p-3 sm:p-5">
      <div className="mb-3.5 flex shrink-0 flex-wrap items-center justify-between gap-2">
        <div>
          <h1 className="flex items-center gap-2 text-lg font-bold tracking-tight text-blue-950">
            <Shield className="h-5 w-5 text-blue-600" />
            Root 账号与入口边界管理
          </h1>
          <p className="text-xs text-slate-500">管理登录账号、人物档案、外部通道身份绑定与群聊接入策略</p>
        </div>

        <div className="flex items-center gap-2">
          <div className="mio-glass flex items-center gap-1 rounded-2xl p-1 text-xs">
            {[
              { id: 'accounts', label: '账号', icon: <Users className="h-3.5 w-3.5" /> },
              { id: 'persons', label: '人物档案', icon: <UserPlus className="h-3.5 w-3.5" /> },
              { id: 'bindings', label: '通道绑定', icon: <Link2 className="h-3.5 w-3.5" /> },
              { id: 'groups', label: '群聊接入', icon: <MessagesSquare className="h-3.5 w-3.5" /> },
            ].map((t) => (
              <button
                key={t.id}
                type="button"
                onClick={() => setTab(t.id as typeof tab)}
                className={`inline-flex cursor-pointer items-center gap-1 rounded-xl px-3 py-1.5 font-semibold transition ${
                  tab === t.id
                    ? 'bg-gradient-to-r from-blue-600 to-blue-500 text-white shadow-sm'
                    : 'text-blue-950/70 hover:bg-white/80'
                }`}
              >
                {t.icon}
                {t.label}
              </button>
            ))}
          </div>
          <button
            type="button"
            onClick={load}
            className="cursor-pointer rounded-xl bg-white p-2 text-blue-700 shadow-xs ring-1 ring-blue-200 hover:bg-blue-50"
          >
            <RefreshCw className={`h-4 w-4 ${loading ? 'animate-spin' : ''}`} />
          </button>
        </div>
      </div>

      <div className="min-h-0 flex-1 overflow-y-auto">
        {!data ? (
          <div className="py-20 text-center text-blue-500">
            <Loader2 className="mx-auto h-6 w-6 animate-spin" />
          </div>
        ) : (
          <>
            {tab === 'accounts' && (
              <div className="mio-card rounded-2xl p-4">
                <div className="mb-3 flex items-center justify-between">
                  <span className="text-xs font-bold text-blue-950">全部账号 ({data.accounts.length})</span>
                  <button
                    type="button"
                    onClick={() => setShowNewAcc(true)}
                    className="inline-flex cursor-pointer items-center gap-1 rounded-xl bg-blue-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-blue-700"
                  >
                    <Plus className="h-3.5 w-3.5" />
                    新建账号
                  </button>
                </div>
                <div className="divide-y divide-blue-50">
                  {data.accounts.map((acc) => {
                    const disabled = Boolean(acc.disabled);
                    return (
                      <div key={acc.account_id} className="flex flex-wrap items-center justify-between gap-2 py-3 text-xs">
                        <div>
                          <div className="flex items-center gap-2">
                            <span className="font-bold text-blue-950">{acc.username}</span>
                            <span className="rounded-lg bg-blue-50 px-2 py-0.5 font-mono text-[10px] font-bold text-blue-700">
                              {acc.role}
                            </span>
                            {disabled && (
                              <span className="rounded-lg bg-rose-50 px-2 py-0.5 text-[10px] font-semibold text-rose-600">
                                已禁用
                              </span>
                            )}
                          </div>
                          <div className="mt-0.5 text-[11px] text-slate-400">
                            关联人物：{personName(acc.person_id)} · 会话纪元 #{acc.session_epoch} · 创建于{' '}
                            {formatTime(acc.created_at)}
                          </div>
                        </div>
                        <div className="flex items-center gap-1.5">
                          <button
                            type="button"
                            onClick={() => resetPassword(acc.account_id, acc.username)}
                            className="cursor-pointer rounded-lg border border-blue-200 bg-white px-2.5 py-1 text-[11px] font-semibold text-blue-700 hover:bg-blue-50"
                          >
                            改密码
                          </button>
                          {acc.role !== 'root' && (
                            <button
                              type="button"
                              onClick={() => toggleAccountDisabled(acc.account_id, disabled)}
                              className={`cursor-pointer rounded-lg px-2.5 py-1 text-[11px] font-semibold ${
                                disabled
                                  ? 'bg-emerald-50 text-emerald-700 hover:bg-emerald-100'
                                  : 'bg-rose-50 text-rose-700 hover:bg-rose-100'
                              }`}
                            >
                              {disabled ? '启用' : '禁用'}
                            </button>
                          )}
                        </div>
                      </div>
                    );
                  })}
                </div>
              </div>
            )}

            {tab === 'persons' && (
              <div className="grid gap-3 md:grid-cols-2">
                {data.persons.map((p) => (
                  <div key={p.person_id} className="mio-card rounded-2xl p-4 text-xs">
                    <div className="flex items-center justify-between">
                      <span className="text-sm font-bold text-blue-950">{p.display_name}</span>
                      <span className="font-mono text-[10px] text-slate-400">{p.person_id}</span>
                    </div>
                    <div className="mt-2 space-y-1 text-slate-600">
                      <div>称呼：{p.preferred_name || '—'}</div>
                      <div>首选通道：{p.preferred_channel || 'web'}</div>
                      <div>
                        额度策略：
                        {p.daily_quota_override !== null && p.daily_quota_override !== undefined
                          ? `自定义 ${p.daily_quota_override}/天`
                          : Boolean(p.use_shared_pool)
                            ? '使用访客共享池'
                            : '默认'}
                      </div>
                      {p.notes && <div className="text-slate-400">备注：{p.notes}</div>}
                    </div>
                  </div>
                ))}
              </div>
            )}

            {tab === 'bindings' && (
              <div className="mio-card rounded-2xl p-4">
                <div className="mb-3 flex items-center justify-between">
                  <span className="text-xs font-bold text-blue-950">通道身份绑定 ({data.bindings.length})</span>
                  <button
                    type="button"
                    onClick={() => {
                      setBindForm((f) => ({ ...f, person_id: data.persons[0]?.person_id || '' }));
                      setShowNewBind(true);
                    }}
                    className="inline-flex cursor-pointer items-center gap-1 rounded-xl bg-blue-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-blue-700"
                  >
                    <Plus className="h-3.5 w-3.5" />
                    新增绑定
                  </button>
                </div>
                <div className="divide-y divide-blue-50">
                  {data.bindings.map((b) => (
                    <div key={b.binding_id} className="flex items-center justify-between gap-2 py-3 text-xs">
                      <div>
                        <div className="flex items-center gap-2">
                          <span className="font-bold text-blue-950">{personName(b.person_id)}</span>
                          <span className="rounded bg-blue-50 px-1.5 py-0.5 font-mono text-[10px] font-semibold text-blue-700">
                            {b.channel_type}:{b.external_user_id}
                          </span>
                          {b.revoked_at && (
                            <span className="rounded bg-slate-100 px-1.5 py-0.5 text-[10px] text-slate-400">
                              已撤销
                            </span>
                          )}
                        </div>
                        <div className="mt-0.5 text-[11px] text-slate-400">
                          实例：{b.channel_instance_id} · 绑定于 {formatTime(b.created_at)}
                        </div>
                      </div>
                      {!b.revoked_at && (
                        <button
                          type="button"
                          onClick={() => revokeBinding(b.binding_id)}
                          className="inline-flex cursor-pointer items-center gap-1 rounded-lg bg-rose-50 px-2.5 py-1 text-[11px] font-semibold text-rose-700 hover:bg-rose-100"
                        >
                          <Trash2 className="h-3 w-3" />
                          软撤销
                        </button>
                      )}
                    </div>
                  ))}
                </div>
              </div>
            )}

            {tab === 'groups' && (
              <div className="mio-card rounded-2xl p-4">
                <div className="mb-3 flex items-center justify-between">
                  <span className="text-xs font-bold text-blue-950">已登记群聊 ({data.groups.length})</span>
                  <button
                    type="button"
                    onClick={() => setShowNewGroup(true)}
                    className="inline-flex cursor-pointer items-center gap-1 rounded-xl bg-blue-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-blue-700"
                  >
                    <Plus className="h-3.5 w-3.5" />
                    登记群聊
                  </button>
                </div>
                {data.groups.length === 0 ? (
                  <p className="py-10 text-center text-xs text-slate-400">暂无已登记群聊</p>
                ) : (
                  <div className="divide-y divide-blue-50">
                    {data.groups.map((g) => (
                      <div key={g.conversation_id} className="flex items-center justify-between py-3 text-xs">
                        <div>
                          <div className="font-bold text-blue-950">{g.title}</div>
                          <div className="mt-0.5 text-[11px] text-slate-400">
                            {g.channel_type}:{g.external_conversation_id} · 管理人：
                            {personName(g.group_manager_person_id)}
                          </div>
                        </div>
                      </div>
                    ))}
                  </div>
                )}
              </div>
            )}
          </>
        )}
      </div>

      {/* 新建账号弹窗 */}
      {showNewAcc && (
        <Modal title="新建账号" onClose={() => setShowNewAcc(false)} onConfirm={createAccount}>
          <div className="space-y-3 text-xs">
            <input
              placeholder="用户名 *"
              value={accForm.username}
              onChange={(e) => setAccForm({ ...accForm, username: e.target.value })}
              className="mio-input"
            />
            <input
              type="password"
              placeholder="初始密码（至少 10 位）*"
              value={accForm.password}
              onChange={(e) => setAccForm({ ...accForm, password: e.target.value })}
              className="mio-input"
            />
            <select
              value={accForm.role}
              onChange={(e) => setAccForm({ ...accForm, role: e.target.value as UserRole })}
              className="mio-input"
            >
              <option value="trusted">trusted (受信任成员)</option>
              <option value="guest">guest (访客)</option>
              <option value="owner">owner (主人)</option>
              <option value="root">root (管理员)</option>
            </select>
            <input
              placeholder="显示名称 *"
              value={accForm.display_name}
              onChange={(e) => setAccForm({ ...accForm, display_name: e.target.value })}
              className="mio-input"
            />
            <input
              placeholder="澪对 TA 的称呼（可选）"
              value={accForm.preferred_name}
              onChange={(e) => setAccForm({ ...accForm, preferred_name: e.target.value })}
              className="mio-input"
            />
          </div>
        </Modal>
      )}

      {/* 新增绑定弹窗 */}
      {showNewBind && data && (
        <Modal title="新增外部通道绑定" onClose={() => setShowNewBind(false)} onConfirm={createBinding}>
          <div className="space-y-3 text-xs">
            <select
              value={bindForm.person_id}
              onChange={(e) => setBindForm({ ...bindForm, person_id: e.target.value })}
              className="mio-input"
            >
              {data.persons.map((p) => (
                <option key={p.person_id} value={p.person_id}>
                  {p.display_name}
                </option>
              ))}
            </select>
            <input
              placeholder="通道类型（如 qq / telegram）"
              value={bindForm.channel_type}
              onChange={(e) => setBindForm({ ...bindForm, channel_type: e.target.value })}
              className="mio-input"
            />
            <input
              placeholder="通道实例 ID（如 qq-main）"
              value={bindForm.channel_instance_id}
              onChange={(e) => setBindForm({ ...bindForm, channel_instance_id: e.target.value })}
              className="mio-input"
            />
            <input
              placeholder="外部用户 ID（如 QQ 号）*"
              value={bindForm.external_user_id}
              onChange={(e) => setBindForm({ ...bindForm, external_user_id: e.target.value })}
              className="mio-input"
            />
          </div>
        </Modal>
      )}

      {/* 新增群聊弹窗 */}
      {showNewGroup && data && (
        <Modal title="登记外部群聊" onClose={() => setShowNewGroup(false)} onConfirm={createGroup}>
          <div className="space-y-3 text-xs">
            <input
              placeholder="群聊名称 *"
              value={groupForm.title}
              onChange={(e) => setGroupForm({ ...groupForm, title: e.target.value })}
              className="mio-input"
            />
            <input
              placeholder="通道类型（如 qq）"
              value={groupForm.channel_type}
              onChange={(e) => setGroupForm({ ...groupForm, channel_type: e.target.value })}
              className="mio-input"
            />
            <input
              placeholder="外部群号 *"
              value={groupForm.external_conversation_id}
              onChange={(e) => setGroupForm({ ...groupForm, external_conversation_id: e.target.value })}
              className="mio-input"
            />
            <select
              value={groupForm.group_manager_person_id}
              onChange={(e) => setGroupForm({ ...groupForm, group_manager_person_id: e.target.value })}
              className="mio-input"
            >
              <option value="">无指定群管理人</option>
              {data.persons.map((p) => (
                <option key={p.person_id} value={p.person_id}>
                  {p.display_name}
                </option>
              ))}
            </select>
          </div>
        </Modal>
      )}
    </div>
  );
};

const Modal: React.FC<{
  title: string;
  onClose: () => void;
  onConfirm: () => void;
  children: React.ReactNode;
}> = ({ title, onClose, onConfirm, children }) => (
  <div
    className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/45 p-4 backdrop-blur-xs"
    onClick={onClose}
  >
    <div
      className="animate-mio-pop w-full max-w-md rounded-3xl bg-white p-5 shadow-2xl"
      onClick={(e) => e.stopPropagation()}
    >
      <div className="mb-4 flex items-center justify-between border-b border-blue-100 pb-3">
        <h3 className="text-sm font-bold text-blue-950">{title}</h3>
        <button type="button" onClick={onClose} className="rounded-full p-1 text-slate-400 hover:bg-slate-100">
          <X className="h-4 w-4" />
        </button>
      </div>
      {children}
      <div className="mt-5 flex justify-end gap-2">
        <button
          type="button"
          onClick={onClose}
          className="cursor-pointer rounded-xl px-4 py-2 text-xs text-slate-600 hover:bg-slate-100"
        >
          取消
        </button>
        <button
          type="button"
          onClick={onConfirm}
          className="inline-flex cursor-pointer items-center gap-1 rounded-xl bg-blue-600 px-4 py-2 text-xs font-semibold text-white hover:bg-blue-700"
        >
          <Check className="h-3.5 w-3.5" />
          确认
        </button>
      </div>
    </div>
  </div>
);
