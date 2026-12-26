import { inject, Injectable, signal } from '@angular/core';
import { AuthService } from './auth.service';
import { ConfigService } from './config.service';
import { DeviceEvent } from '../models/models';

const RECONNECT_MS = 5_000;

@Injectable({ providedIn: 'root' })
export class EventsService {
  private readonly auth = inject(AuthService);
  private readonly config = inject(ConfigService);

  private readonly eventsState = signal<DeviceEvent[]>([]);
  private readonly unreadState = signal(false);

  readonly events = this.eventsState.asReadonly();
  readonly hasUnread = this.unreadState.asReadonly();

  private controller: AbortController | null = null;
  private retryTimer: ReturnType<typeof setTimeout> | null = null;
  private generation = 0;
  private started = false;
  private primed = false;

  start(): void {
    if (this.started) {
      return;
    }
    this.started = true;
    this.connect();
  }

  stop(): void {
    this.started = false;
    this.generation += 1;
    this.controller?.abort();
    this.controller = null;
    if (this.retryTimer !== null) {
      clearTimeout(this.retryTimer);
      this.retryTimer = null;
    }
  }

  markRead(): void {
    this.unreadState.set(false);
  }

  private connect(): void {
    if (!this.started) {
      return;
    }
    this.controller?.abort();
    const controller = new AbortController();
    this.controller = controller;
    const generation = ++this.generation;
    void this.runStream(controller, generation);
  }

  private async runStream(controller: AbortController, generation: number): Promise<void> {
    const token = this.auth.token() ?? '';
    try {
      const response = await fetch(`${this.config.apiBaseUrl()}events/stream`, {
        headers: { Authorization: `Bearer ${token}` },
        cache: 'no-store',
        signal: controller.signal,
      });

      if (response.status === 401) {
        if (generation === this.generation && this.auth.token()) {
          this.auth.logout();
        }
        return;
      }

      if (!response.ok || !response.body) {
        throw new Error(`Events stream failed: HTTP ${response.status}`);
      }

      const reader = response.body.getReader();
      const decoder = new TextDecoder();
      let buffer = '';

      for (;;) {
        const { value, done } = await reader.read();
        if (done) {
          break;
        }
        if (generation !== this.generation) {
          return;
        }

        buffer = (buffer + decoder.decode(value, { stream: true })).replace(/\r\n/g, '\n');
        let sep = buffer.indexOf('\n\n');
        while (sep >= 0) {
          const frame = buffer.slice(0, sep);
          buffer = buffer.slice(sep + 2);
          if (generation === this.generation && this.started) {
            this.handleFrame(frame);
          }
          sep = buffer.indexOf('\n\n');
        }
      }

      if (generation === this.generation) {
        this.scheduleReconnect(generation);
      }
    } catch (error: unknown) {
      if (
        generation !== this.generation ||
        (error instanceof DOMException && error.name === 'AbortError')
      ) {
        return;
      }
      this.scheduleReconnect(generation);
    }
  }

  private scheduleReconnect(generation: number): void {
    if (!this.started || generation !== this.generation) {
      return;
    }
    if (this.retryTimer !== null) {
      clearTimeout(this.retryTimer);
    }
    this.retryTimer = setTimeout(() => {
      this.retryTimer = null;
      if (this.started && generation === this.generation) {
        this.connect();
      }
    }, RECONNECT_MS);
  }

  private handleFrame(frame: string): void {
    let event = 'message';
    const data: string[] = [];
    frame.split('\n').forEach((line) => {
      if (line.startsWith('event:')) {
        event = line.slice(6).trim();
      } else if (line.startsWith('data:')) {
        data.push(line.slice(5).trimStart());
      }
    });
    if (data.length === 0) {
      return;
    }

    let payload: unknown;
    try {
      payload = JSON.parse(data.join('\n'));
    } catch {
      return;
    }

    if (event === 'snapshot') {
      const snapshot = (payload as { events?: DeviceEvent[] })?.events;
      this.eventsState.set(Array.isArray(snapshot) ? snapshot : []);
      this.primed = true;
    } else if (event === 'event') {
      const incoming = payload as DeviceEvent;
      if (!incoming || !incoming.deviceId) {
        return;
      }

      this.eventsState.update((list) => {
        const index = list.findIndex((item) => item.deviceId === incoming.deviceId);
        if (index < 0) {
          return [...list, incoming];
        }
        const next = list.slice();
        next[index] = incoming;
        return next;
      });

      if (this.primed) {
        this.unreadState.set(true);
      }
      this.primed = true;
    }
  }
}
