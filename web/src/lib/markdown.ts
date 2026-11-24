import MarkdownIt from 'markdown-it';
import hljs from 'highlight.js/lib/core';
import javascript from 'highlight.js/lib/languages/javascript';
import typescript from 'highlight.js/lib/languages/typescript';
import python from 'highlight.js/lib/languages/python';
import csharp from 'highlight.js/lib/languages/csharp';
import json from 'highlight.js/lib/languages/json';
import bash from 'highlight.js/lib/languages/bash';
import powershell from 'highlight.js/lib/languages/powershell';
import sql from 'highlight.js/lib/languages/sql';
import css from 'highlight.js/lib/languages/css';
import xml from 'highlight.js/lib/languages/xml';
import yaml from 'highlight.js/lib/languages/yaml';
import rust from 'highlight.js/lib/languages/rust';
import go from 'highlight.js/lib/languages/go';
import cpp from 'highlight.js/lib/languages/cpp';
import katex from 'katex';

hljs.registerLanguage('javascript', javascript);
hljs.registerLanguage('js', javascript);
hljs.registerLanguage('typescript', typescript);
hljs.registerLanguage('ts', typescript);
hljs.registerLanguage('python', python);
hljs.registerLanguage('py', python);
hljs.registerLanguage('csharp', csharp);
hljs.registerLanguage('cs', csharp);
hljs.registerLanguage('json', json);
hljs.registerLanguage('bash', bash);
hljs.registerLanguage('sh', bash);
hljs.registerLanguage('shell', bash);
hljs.registerLanguage('powershell', powershell);
hljs.registerLanguage('ps1', powershell);
hljs.registerLanguage('sql', sql);
hljs.registerLanguage('css', css);
hljs.registerLanguage('html', xml);
hljs.registerLanguage('xml', xml);
hljs.registerLanguage('yaml', yaml);
hljs.registerLanguage('yml', yaml);
hljs.registerLanguage('rust', rust);
hljs.registerLanguage('go', go);
hljs.registerLanguage('cpp', cpp);
hljs.registerLanguage('c', cpp);

function escapeHtml(raw: string): string {
  return raw
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

const md = new MarkdownIt({
  html: false, // 严格禁用原始 HTML，防止 XSS
  breaks: true,
  linkify: true,
  typographer: false,
  highlight(str: string, lang: string): string {
    const cleanLang = (lang || '').trim().toLowerCase();
    let highlighted = '';
    if (cleanLang && hljs.getLanguage(cleanLang)) {
      try {
        highlighted = hljs.highlight(str, { language: cleanLang, ignoreIllegals: true }).value;
      } catch {
        highlighted = escapeHtml(str);
      }
    } else {
      highlighted = escapeHtml(str);
    }
    const label = escapeHtml(cleanLang || 'text');
    const encoded = encodeURIComponent(str);
    return `<div class="mio-code-block"><div class="mio-code-head"><span>${label}</span><button type="button" class="mio-copy-btn" data-copy="${encoded}">复制</button></div><pre><code class="hljs">${highlighted}</code></pre></div>`;
  },
});

// Safe link targets
const defaultLinkOpen =
  md.renderer.rules.link_open ||
  ((tokens, idx, options, _env, self) => self.renderToken(tokens, idx, options));

md.renderer.rules.link_open = (tokens, idx, options, env, self) => {
  const href = tokens[idx].attrGet('href') || '';
  if (!/^(https?:|mailto:|\/|#)/i.test(href)) {
    tokens[idx].attrSet('href', '#');
  }
  tokens[idx].attrSet('target', '_blank');
  tokens[idx].attrSet('rel', 'noopener noreferrer');
  return defaultLinkOpen(tokens, idx, options, env, self);
};

function renderMathSafe(expr: string, displayMode: boolean): string {
  try {
    return katex.renderToString(expr.trim(), {
      displayMode,
      throwOnError: false,
      strict: false,
      trust: false,
    });
  } catch {
    return escapeHtml(expr);
  }
}

export function renderMarkdown(source: string): string {
  if (!source) return '';

  // Protect fenced code blocks & inline code from math extraction
  const placeholders: string[] = [];
  const stash = (html: string) => {
    const token = `@@MIO_MATH_${placeholders.length}@@`;
    placeholders.push(html);
    return token;
  };

  // Split by fenced code blocks first
  const segments = source.split(/(```[\s\S]*?```|`[^`\n]+`)/g);
  const processed = segments
    .map((seg, idx) => {
      if (idx % 2 === 1) return seg; // code segment untouched
      // Display math: $$...$$ or \[...\]
      let out = seg.replace(/\$\$([\s\S]+?)\$\$/g, (_, expr) =>
        stash(`<div class="mio-math-block">${renderMathSafe(expr, true)}</div>`),
      );
      out = out.replace(/\\\[([\s\S]+?)\\\]/g, (_, expr) =>
        stash(`<div class="mio-math-block">${renderMathSafe(expr, true)}</div>`),
      );
      // Inline math: \(...\) or $...$ (avoid currency like $100)
      out = out.replace(/\\\((.+?)\\\)/g, (_, expr) => stash(renderMathSafe(expr, false)));
      out = out.replace(/(?<!\\)\$([^\s$](?:[^$\n]*?[^\s$])?)\$(?!\d)/g, (_, expr) =>
        stash(renderMathSafe(expr, false)),
      );
      return out;
    })
    .join('');

  let html = md.render(processed);
  html = html.replace(/@@MIO_MATH_(\d+)@@/g, (_, idx) => placeholders[Number(idx)] ?? '');
  return html;
}
