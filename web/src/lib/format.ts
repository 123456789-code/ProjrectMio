export function uuid(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (c) => {
    const r = (Math.random() * 16) | 0;
    const v = c === 'x' ? r : (r & 0x3) | 0x8;
    return v.toString(16);
  });
}

export function formatTime(iso: string | null | undefined, withSeconds = false): string {
  if (!iso) return '—';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  const now = new Date();
  const sameDay =
    d.getFullYear() === now.getFullYear() &&
    d.getMonth() === now.getMonth() &&
    d.getDate() === now.getDate();
  const hh = String(d.getHours()).padStart(2, '0');
  const mm = String(d.getMinutes()).padStart(2, '0');
  const ss = String(d.getSeconds()).padStart(2, '0');
  const clock = withSeconds ? `${hh}:${mm}:${ss}` : `${hh}:${mm}`;
  if (sameDay) return clock;
  const mo = String(d.getMonth() + 1).padStart(2, '0');
  const dd = String(d.getDate()).padStart(2, '0');
  if (d.getFullYear() === now.getFullYear()) return `${mo}-${dd} ${clock}`;
  return `${d.getFullYear()}-${mo}-${dd} ${clock}`;
}

export function formatFullDateTime(iso: string | null | undefined): string {
  if (!iso) return '—';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  return d.toLocaleString('zh-CN', {
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
    hour12: false,
  });
}

export function formatBytes(bytes: number | null | undefined): string {
  if (bytes === null || bytes === undefined || Number.isNaN(bytes)) return '0 B';
  if (bytes < 1024) return `${bytes} B`;
  const units = ['KB', 'MB', 'GB', 'TB'];
  let val = bytes / 1024;
  let i = 0;
  while (val >= 1024 && i < units.length - 1) {
    val /= 1024;
    i++;
  }
  return `${val.toFixed(val >= 100 ? 0 : val >= 10 ? 1 : 2)} ${units[i]}`;
}

export function formatDuration(seconds: number | null | undefined): string {
  if (!seconds || seconds < 0) return '0s';
  const d = Math.floor(seconds / 86400);
  const h = Math.floor((seconds % 86400) / 3600);
  const m = Math.floor((seconds % 3600) / 60);
  const s = Math.floor(seconds % 60);
  const parts: string[] = [];
  if (d > 0) parts.push(`${d}天`);
  if (h > 0) parts.push(`${h}小时`);
  if (m > 0) parts.push(`${m}分`);
  if (parts.length === 0 || (d === 0 && h === 0)) parts.push(`${s}秒`);
  return parts.join(' ');
}

export function formatCountdown(expiresAt: string | null | undefined, nowMs: number): {
  expired: boolean;
  label: string;
  remainingSec: number;
} {
  if (!expiresAt) return { expired: true, label: '已过期', remainingSec: 0 };
  const target = new Date(expiresAt).getTime();
  const diff = Math.max(0, Math.floor((target - nowMs) / 1000));
  if (diff <= 0) return { expired: true, label: '已过期', remainingSec: 0 };
  const h = Math.floor(diff / 3600);
  const m = Math.floor((diff % 3600) / 60);
  const s = diff % 60;
  if (h > 0) {
    return {
      expired: false,
      label: `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`,
      remainingSec: diff,
    };
  }
  return {
    expired: false,
    label: `${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`,
    remainingSec: diff,
  };
}

export function channelLabel(channel: string | null | undefined): string {
  const c = (channel || '').toLowerCase();
  if (c === 'web' || c === 'webui') return 'Web';
  if (c === 'qq') return 'QQ';
  if (c === 'telegram' || c === 'tg') return 'Telegram';
  if (c === 'initiative') return '主动';
  if (c === 'reminder') return '提醒';
  if (c === 'unified') return '主线';
  return channel || 'Web';
}

export interface DiffLine {
  type: 'same' | 'add' | 'del';
  text: string;
}

export function computeLineDiff(oldText: string, newText: string): DiffLine[] {
  const a = oldText.split(/\r?\n/);
  const b = newText.split(/\r?\n/);
  const m = a.length;
  const n = b.length;
  const dp: number[][] = Array.from({ length: m + 1 }, () => new Array(n + 1).fill(0));
  for (let i = m - 1; i >= 0; i--) {
    for (let j = n - 1; j >= 0; j--) {
      if (a[i] === b[j]) dp[i][j] = dp[i + 1][j + 1] + 1;
      else dp[i][j] = Math.max(dp[i + 1][j], dp[i][j + 1]);
    }
  }
  const res: DiffLine[] = [];
  let i = 0;
  let j = 0;
  while (i < m && j < n) {
    if (a[i] === b[j]) {
      res.push({ type: 'same', text: a[i] });
      i++;
      j++;
    } else if (dp[i + 1][j] >= dp[i][j + 1]) {
      res.push({ type: 'del', text: a[i] });
      i++;
    } else {
      res.push({ type: 'add', text: b[j] });
      j++;
    }
  }
  while (i < m) res.push({ type: 'del', text: a[i++] });
  while (j < n) res.push({ type: 'add', text: b[j++] });
  return res;
}
