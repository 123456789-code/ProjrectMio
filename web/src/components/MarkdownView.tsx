import React, { useMemo } from 'react';
import { renderMarkdown } from '../lib/markdown';

interface MarkdownViewProps {
  text: string;
  variant?: 'mio' | 'user';
  className?: string;
}

export const MarkdownView: React.FC<MarkdownViewProps> = React.memo(
  ({ text, variant = 'mio', className = '' }) => {
    const html = useMemo(() => renderMarkdown(text), [text]);

    const handleClick = (e: React.MouseEvent<HTMLDivElement>) => {
      const target = e.target as HTMLElement | null;
      const btn = target?.closest('.mio-copy-btn') as HTMLButtonElement | null;
      if (!btn) return;
      const encoded = btn.getAttribute('data-copy');
      if (!encoded) return;
      try {
        const raw = decodeURIComponent(encoded);
        navigator.clipboard?.writeText(raw);
        const old = btn.textContent;
        btn.textContent = '已复制';
        window.setTimeout(() => {
          btn.textContent = old || '复制';
        }, 1400);
      } catch {
        // ignore
      }
    };

    return (
      <div
        onClick={handleClick}
        className={`mio-md ${variant === 'user' ? 'mio-md-user' : ''} ${className}`}
        dangerouslySetInnerHTML={{ __html: html }}
      />
    );
  },
);
