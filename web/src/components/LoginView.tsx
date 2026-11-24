import React, { useEffect, useState } from 'react';
import { Lock, User, Sparkles, Waves, AlertCircle, ShieldCheck } from 'lucide-react';
import { api, ApiError } from '../lib/api';
import type { BootstrapStatus, MeProfile } from '../types/api';

interface LoginViewProps {
  onLoggedIn: (me: MeProfile) => void;
}

export const LoginView: React.FC<LoginViewProps> = ({ onLoggedIn }) => {
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [bootstrap, setBootstrap] = useState<BootstrapStatus | null>(null);

  useEffect(() => {
    api
      .bootstrapStatus()
      .then(setBootstrap)
      .catch(() => {});
  }, []);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!username.trim() || !password) {
      setError('请输入用户名和密码');
      return;
    }
    setSubmitting(true);
    setError(null);
    try {
      await api.login(username.trim(), password);
      const me = await api.me();
      onLoggedIn(me);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : '登录失败，请检查网络连接');
    } finally {
      setSubmitting(false);
    }
  };

  const needsInit = bootstrap && (!bootstrap.has_root || !bootstrap.has_owner);

  return (
    <div className="mio-canvas-bg relative flex h-full w-full items-center justify-center overflow-y-auto p-4 sm:p-8">
      {/* 柔和海洋氛围光晕 */}
      <div className="pointer-events-none fixed inset-0 overflow-hidden">
        <div className="absolute -left-24 -top-24 h-96 w-96 rounded-full bg-blue-300/25 blur-3xl" />
        <div className="absolute -bottom-24 -right-24 h-96 w-96 rounded-full bg-indigo-300/20 blur-3xl" />
      </div>

      <div className="mio-glass-strong relative z-10 grid w-full max-w-4xl grid-cols-1 overflow-hidden rounded-[2rem] shadow-2xl shadow-blue-950/10 md:grid-cols-12">
        {/* 左侧：御坂澪形象展示舞台 */}
        <div className="relative flex flex-col items-center justify-between overflow-hidden bg-gradient-to-br from-[#e7f1ff] via-[#f2f7ff] to-[#ebe8fe] p-6 sm:p-8 md:col-span-5">
          {/* 顶部小徽章 */}
          <div className="z-10 flex w-full items-center justify-between">
            <span className="inline-flex items-center gap-1.5 rounded-full bg-white/85 px-3 py-1 text-xs font-semibold text-blue-900 shadow-sm ring-1 ring-blue-200/70">
              <Waves className="h-3.5 w-3.5 text-blue-500" />
              ProjectMio
            </span>
            <span className="inline-flex items-center gap-1 rounded-full bg-amber-50/90 px-2.5 py-1 text-[11px] font-medium text-amber-800 ring-1 ring-amber-200/80">
              <Sparkles className="h-3 w-3 text-amber-500" />
              深海观测站
            </span>
          </div>

          {/* 立绘 */}
          <div className="relative my-4 flex flex-col items-center">
            <div className="absolute inset-4 rounded-full bg-gradient-to-tr from-blue-300/35 via-sky-200/30 to-violet-200/30 blur-2xl" />
            <img
              src="./assets/mio-full.jpg"
              alt="御坂澪"
              className="animate-mio-float relative z-10 h-52 w-auto rounded-3xl object-contain shadow-xl shadow-blue-900/10 ring-2 ring-white/80 md:h-80"
            />
          </div>

          {/* 底部标语 */}
          <div className="z-10 text-center">
            <h2 className="text-lg font-bold tracking-tight text-blue-950">御坂澪 · Misaka Mio</h2>
            <p className="mt-1 text-xs text-blue-900/65">
              跨通道自然对话 · 五层衰减记忆 · 全透明观测
            </p>
          </div>
        </div>

        {/* 右侧：精致登录表单 */}
        <div className="flex flex-col justify-center bg-white/85 p-7 sm:p-10 md:col-span-7">
          <div className="mb-7">
            <div className="flex items-center gap-3">
              <img
                src="./assets/mio-avatar.jpg"
                alt="Mio"
                className="h-11 w-11 rounded-2xl object-cover shadow-md ring-2 ring-blue-100"
              />
              <div>
                <h1 className="text-2xl font-bold tracking-tight text-blue-950">欢迎回来</h1>
                <p className="text-xs text-slate-500">请使用你的账号登录御坂澪工作台</p>
              </div>
            </div>
          </div>

          {needsInit && (
            <div className="mb-5 rounded-2xl border border-amber-200 bg-amber-50/90 p-3.5 text-xs text-amber-900">
              <div className="flex items-center gap-1.5 font-semibold">
                <AlertCircle className="h-4 w-4 text-amber-600" />
                系统尚未完成首次初始化
              </div>
              <p className="mt-1 leading-relaxed text-amber-800/90">
                请先在本机终端运行 <code className="rounded bg-amber-100 px-1 py-0.5">Mio.Host init-root</code> 与{' '}
                <code className="rounded bg-amber-100 px-1 py-0.5">Mio.Host init-owner</code> 创建管理员与主人账号。
              </p>
            </div>
          )}

          {error && (
            <div className="animate-mio-pop mb-5 flex items-center gap-2 rounded-2xl border border-rose-200 bg-rose-50/90 px-3.5 py-2.5 text-xs font-medium text-rose-700">
              <AlertCircle className="h-4 w-4 shrink-0 text-rose-500" />
              <span>{error}</span>
            </div>
          )}

          <form onSubmit={handleSubmit} className="space-y-4">
            <div>
              <label className="mb-1.5 block text-xs font-semibold text-blue-950/80">用户名</label>
              <div className="relative">
                <User className="pointer-events-none absolute left-3.5 top-1/2 h-4 w-4 -translate-y-1/2 text-blue-400" />
                <input
                  type="text"
                  autoComplete="username"
                  autoFocus
                  value={username}
                  onChange={(e) => setUsername(e.target.value)}
                  placeholder="输入用户名"
                  className="w-full rounded-xl border border-blue-200/80 bg-blue-50/35 py-2.5 pl-10 pr-4 text-sm text-blue-950 outline-none transition placeholder:text-slate-400 focus:border-blue-500 focus:bg-white focus:ring-4 focus:ring-blue-500/10"
                />
              </div>
            </div>

            <div>
              <label className="mb-1.5 block text-xs font-semibold text-blue-950/80">密码</label>
              <div className="relative">
                <Lock className="pointer-events-none absolute left-3.5 top-1/2 h-4 w-4 -translate-y-1/2 text-blue-400" />
                <input
                  type="password"
                  autoComplete="current-password"
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                  placeholder="输入密码"
                  className="w-full rounded-xl border border-blue-200/80 bg-blue-50/35 py-2.5 pl-10 pr-4 text-sm text-blue-950 outline-none transition placeholder:text-slate-400 focus:border-blue-500 focus:bg-white focus:ring-4 focus:ring-blue-500/10"
                />
              </div>
            </div>

            <button
              type="submit"
              disabled={submitting}
              className="mt-2 flex w-full cursor-pointer items-center justify-center gap-2 rounded-xl bg-gradient-to-r from-blue-600 to-blue-500 px-4 py-3 text-sm font-semibold text-white shadow-lg shadow-blue-600/25 transition hover:from-blue-700 hover:to-blue-600 active:scale-[0.99] disabled:cursor-not-allowed disabled:opacity-60"
            >
              {submitting ? '正在连接...' : '登录进入'}
            </button>
          </form>

          <div className="mt-7 flex items-center justify-between border-t border-blue-100 pt-4 text-[11px] text-slate-400">
            <span className="inline-flex items-center gap-1">
              <ShieldCheck className="h-3.5 w-3.5 text-emerald-500" />
              HttpOnly Cookie 同源保护
            </span>
            <span>{bootstrap?.public_mode ? '公网反代模式' : '本机直连模式'}</span>
          </div>
        </div>
      </div>
    </div>
  );
};
