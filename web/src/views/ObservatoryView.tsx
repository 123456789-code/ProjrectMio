import React, { useEffect, useState } from 'react';
import { Activity, Brain, Sparkles, Compass, ScrollText } from 'lucide-react';
import { TracesTab } from './observatory/TracesTab';
import { MemoryTab } from './observatory/MemoryTab';
import { PersonaTab } from './observatory/PersonaTab';
import { InitiativeTab } from './observatory/InitiativeTab';
import { AuditTab } from './observatory/AuditTab';

export type ObservatorySubTab = 'traces' | 'memory' | 'persona' | 'initiative' | 'audit';

interface ObservatoryViewProps {
  focusTraceId: string | null;
  onClearFocusTrace: () => void;
  onInspectTrace: (traceId: string) => void;
}

const TABS: { id: ObservatorySubTab; label: string; icon: React.ReactNode }[] = [
  { id: 'traces', label: '回合透视', icon: <Activity className="h-3.5 w-3.5" /> },
  { id: 'memory', label: '记忆库', icon: <Brain className="h-3.5 w-3.5" /> },
  { id: 'persona', label: '人格演化', icon: <Sparkles className="h-3.5 w-3.5" /> },
  { id: 'initiative', label: '自主与 POI', icon: <Compass className="h-3.5 w-3.5" /> },
  { id: 'audit', label: '审计日志', icon: <ScrollText className="h-3.5 w-3.5" /> },
];

export const ObservatoryView: React.FC<ObservatoryViewProps> = ({
  focusTraceId,
  onClearFocusTrace,
  onInspectTrace,
}) => {
  const [subTab, setSubTab] = useState<ObservatorySubTab>('traces');

  useEffect(() => {
    if (focusTraceId) {
      setSubTab('traces');
    }
  }, [focusTraceId]);

  return (
    <div className="flex h-full min-h-0 flex-col overflow-hidden p-3 sm:p-5">
      {/* 顶部子标签导航 */}
      <div className="mb-3.5 flex shrink-0 flex-wrap items-center justify-between gap-2">
        <div>
          <h1 className="text-lg font-bold tracking-tight text-blue-950">透明观测台</h1>
          <p className="text-xs text-slate-500">透视御坂澪的每一轮输入、五层记忆衰减、人格演化与自主心流</p>
        </div>
        <div className="mio-glass flex flex-wrap items-center gap-1 rounded-2xl p-1">
          {TABS.map((t) => {
            const active = subTab === t.id;
            return (
              <button
                key={t.id}
                type="button"
                onClick={() => setSubTab(t.id)}
                className={`inline-flex cursor-pointer items-center gap-1.5 rounded-xl px-3 py-1.5 text-xs font-semibold transition ${
                  active
                    ? 'bg-gradient-to-r from-blue-600 to-blue-500 text-white shadow-sm'
                    : 'text-blue-950/70 hover:bg-white/80 hover:text-blue-950'
                }`}
              >
                {t.icon}
                {t.label}
              </button>
            );
          })}
        </div>
      </div>

      {/* 子视图舞台 */}
      <div className="min-h-0 flex-1 overflow-hidden">
        {subTab === 'traces' && (
          <TracesTab focusTraceId={focusTraceId} onClearFocus={onClearFocusTrace} />
        )}
        {subTab === 'memory' && <MemoryTab />}
        {subTab === 'persona' && <PersonaTab />}
        {subTab === 'initiative' && <InitiativeTab onInspectTrace={onInspectTrace} />}
        {subTab === 'audit' && <AuditTab />}
      </div>
    </div>
  );
};
