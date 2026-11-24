import React, { createContext, useCallback, useContext, useMemo, useState } from 'react';
import { CheckCircle2, AlertTriangle, Info, XCircle, X } from 'lucide-react';

export type ToastKind = 'success' | 'error' | 'info' | 'warning';

interface ToastItem {
  id: number;
  kind: ToastKind;
  message: string;
}

interface ToastContextValue {
  push: (message: string, kind?: ToastKind) => void;
}

const ToastContext = createContext<ToastContextValue>({ push: () => {} });

export function useToast() {
  return useContext(ToastContext);
}

export function ToastProvider({ children }: { children: React.ReactNode }) {
  const [items, setItems] = useState<ToastItem[]>([]);

  const push = useCallback((message: string, kind: ToastKind = 'info') => {
    const id = Date.now() + Math.random();
    setItems((prev) => {
      const deduped = prev.filter((item) => item.message !== message);
      return [...deduped.slice(-3), { id, kind, message }];
    });
    window.setTimeout(() => {
      setItems((prev) => prev.filter((item) => item.id !== id));
    }, 3600);
  }, []);

  const dismiss = (id: number) => setItems((prev) => prev.filter((item) => item.id !== id));
  const value = useMemo(() => ({ push }), [push]);

  return (
    <ToastContext.Provider value={value}>
      {children}
      <div className="pointer-events-none fixed bottom-20 right-4 z-[90] flex flex-col gap-2 md:bottom-5">
        {items.map((item) => (
          <div
            key={item.id}
            className={`pointer-events-auto animate-mio-pop flex items-center gap-2.5 rounded-2xl px-4 py-2.5 text-sm font-medium shadow-lg backdrop-blur-xl border ${
              item.kind === 'success'
                ? 'bg-emerald-50/95 border-emerald-200 text-emerald-900'
                : item.kind === 'error'
                  ? 'bg-rose-50/95 border-rose-200 text-rose-900'
                  : item.kind === 'warning'
                    ? 'bg-amber-50/95 border-amber-200 text-amber-900'
                    : 'bg-white/95 border-blue-200/80 text-blue-950'
            }`}
          >
            {item.kind === 'success' && <CheckCircle2 className="h-4 w-4 shrink-0 text-emerald-500" />}
            {item.kind === 'error' && <XCircle className="h-4 w-4 shrink-0 text-rose-500" />}
            {item.kind === 'warning' && <AlertTriangle className="h-4 w-4 shrink-0 text-amber-500" />}
            {item.kind === 'info' && <Info className="h-4 w-4 shrink-0 text-blue-500" />}
            <span className="max-w-xs leading-snug">{item.message}</span>
            <button
              type="button"
              onClick={() => dismiss(item.id)}
              className="ml-1 rounded-full p-0.5 opacity-60 hover:opacity-100"
              aria-label="关闭通知"
            >
              <X className="h-3.5 w-3.5" />
            </button>
          </div>
        ))}
      </div>
    </ToastContext.Provider>
  );
}
