import { Component, computed, effect, inject } from '@angular/core';
import { EventsService } from '../../core/events.service';
import { DeviceEvent } from '../../models/models';

@Component({
  selector: 'app-events',
  templateUrl: './events.html',
  styleUrl: './events.scss',
})
export class Events {
  private readonly eventsService = inject(EventsService);

  readonly events = this.eventsService.events;

  readonly sorted = computed<DeviceEvent[]>(() =>
    [...this.events()].sort((a, b) => this.parseTime(b.eventTime) - this.parseTime(a.eventTime)),
  );

  constructor() {
    this.eventsService.start();
    this.eventsService.markRead();

    effect(() => {
      this.events();
      this.eventsService.markRead();
    });
  }

  statusClass(status: string): string {
    if (status === 'error') {
      return 'badge text-bg-danger';
    }
    if (status === 'offline') {
      return 'badge text-bg-secondary';
    }
    return 'badge text-bg-success';
  }

  private parseTime(value: string): number {
    if (!value) {
      return Date.now();
    }
    const date = new Date(value.replace(' ', 'T'));
    return Number.isNaN(date.getTime()) ? Date.now() : date.getTime();
  }
}
