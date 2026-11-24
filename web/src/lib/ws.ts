import type { WsEnvelope } from '../types/api';

export type WsStatus = 'disconnected' | 'connecting' | 'connected' | 'reconnecting';

type EventListener = (envelope: WsEnvelope) => void;
type StatusListener = (status: WsStatus) => void;
type ReconnectListener = () => void;

export class MioSocketClient {
  private ws: WebSocket | null = null;
  private status: WsStatus = 'disconnected';
  private active = false;
  private attempt = 0;
  private reconnectTimer: number | null = null;
  private pingTimer: number | null = null;
  private hadConnectedOnce = false;

  private eventListeners = new Set<EventListener>();
  private statusListeners = new Set<StatusListener>();
  private reconnectListeners = new Set<ReconnectListener>();

  getStatus(): WsStatus {
    return this.status;
  }

  onEvent(fn: EventListener): () => void {
    this.eventListeners.add(fn);
    return () => this.eventListeners.delete(fn);
  }

  onStatus(fn: StatusListener): () => void {
    this.statusListeners.add(fn);
    fn(this.status);
    return () => this.statusListeners.delete(fn);
  }

  onReconnect(fn: ReconnectListener): () => void {
    this.reconnectListeners.add(fn);
    return () => this.reconnectListeners.delete(fn);
  }

  private setStatus(next: WsStatus) {
    if (this.status === next) return;
    this.status = next;
    for (const fn of this.statusListeners) fn(next);
  }

  connect() {
    if (this.active) return;
    this.active = true;
    this.attempt = 0;
    this.open();
  }

  disconnect() {
    this.active = false;
    this.hadConnectedOnce = false;
    this.clearTimers();
    if (this.ws) {
      try {
        this.ws.onopen = null;
        this.ws.onmessage = null;
        this.ws.onerror = null;
        this.ws.onclose = null;
        this.ws.close(1000, 'logout');
      } catch {
        // ignore
      }
      this.ws = null;
    }
    this.setStatus('disconnected');
  }

  private clearTimers() {
    if (this.reconnectTimer !== null) {
      window.clearTimeout(this.reconnectTimer);
      this.reconnectTimer = null;
    }
    if (this.pingTimer !== null) {
      window.clearInterval(this.pingTimer);
      this.pingTimer = null;
    }
  }

  private open() {
    if (!this.active) return;
    this.clearTimers();
    this.setStatus(this.attempt === 0 ? 'connecting' : 'reconnecting');

    const proto = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
    const url = `${proto}//${window.location.host}/api/ws`;
    const ws = new WebSocket(url);
    this.ws = ws;

    ws.onopen = () => {
      if (!this.active) {
        ws.close();
        return;
      }
      const isReconnect = this.hadConnectedOnce;
      this.hadConnectedOnce = true;
      this.attempt = 0;
      this.setStatus('connected');

      this.pingTimer = window.setInterval(() => {
        if (this.ws && this.ws.readyState === WebSocket.OPEN) {
          this.ws.send(JSON.stringify({ type: 'ping' }));
        }
      }, 25000);

      if (isReconnect) {
        for (const fn of this.reconnectListeners) fn();
      }
    };

    ws.onmessage = (ev) => {
      try {
        const parsed = JSON.parse(String(ev.data)) as WsEnvelope;
        if (parsed && parsed.event) {
          for (const fn of this.eventListeners) fn(parsed);
        }
      } catch {
        // ignore malformed frames
      }
    };

    ws.onerror = () => {
      // onclose handles reconnect
    };

    ws.onclose = () => {
      this.ws = null;
      this.clearTimers();
      if (!this.active) {
        this.setStatus('disconnected');
        return;
      }
      this.attempt += 1;
      this.setStatus('reconnecting');
      const delay = Math.min(15000, 1000 * Math.pow(2, Math.min(this.attempt - 1, 4)));
      this.reconnectTimer = window.setTimeout(() => this.open(), delay);
    };
  }
}

export const mioSocket = new MioSocketClient();
