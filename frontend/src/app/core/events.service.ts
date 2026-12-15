import { inject, Injectable, signal } from '@angular/core';
import { ApiService } from './api.service';
import { DeviceEvent } from '../models/models';

const POLL_MS = 15_000;

@Injectable({ providedIn: 'root' })
export class EventsService {
  private readonly api = inject(ApiService);

  private readonly eventsState = signal<DeviceEvent[]>([]);
  private readonly unreadState = signal(false);

  readonly events = this.eventsState.asReadonly();
  readonly hasUnread = this.unreadState.asReadonly();

  private timer: ReturnType<typeof setInterval> | null = null;
  private started = false;
  private primed = false;
  private snapshot = new Map<string, string>();

  start(): void {
    if (this.started) {
      return;
    }
    this.started = true;
    this.load();
    this.timer = setInterval(() => this.load(), POLL_MS);
  }

  stop(): void {
    this.started = false;
    if (this.timer !== null) {
      clearInterval(this.timer);
      this.timer = null;
    }
  }

  markRead(): void {
    this.unreadState.set(false);
  }

  private load(): void {
    this.api.get<DeviceEvent[]>('events').subscribe({
      next: (list) => {
        const next = new Map<string, string>();
        let changed = false;

        for (const event of list) {
          const fingerprint = `${event.eventTime}|${event.status}|${event.type}`;
          next.set(event.deviceId, fingerprint);
          if (this.snapshot.get(event.deviceId) !== fingerprint) {
            changed = true;
          }
        }

        this.snapshot = next;
        this.eventsState.set(list);

        if (this.primed && changed) {
          this.unreadState.set(true);
        }
        this.primed = true;
      },
      error: () => {
        // Events are best-effort; keep the last good list on transient errors.
      },
    });
  }
}
