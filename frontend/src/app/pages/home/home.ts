import {
  Component,
  computed,
  effect,
  ElementRef,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { Chart, registerables } from 'chart.js';
import { forkJoin } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { extractErrorMessage } from '../../core/api-error';
import { AiSummary } from '../../components/ai-summary/ai-summary';
import { Device, Role, User } from '../../models/models';

Chart.register(...registerables);

interface CountedState {
  label: string;
  value: number;
}

@Component({
  selector: 'app-home',
  imports: [AiSummary],
  templateUrl: './home.html',
  styleUrl: './home.scss',
})
export class Home {
  private readonly api = inject(ApiService);

  readonly users = signal<User[]>([]);
  readonly roles = signal<Role[]>([]);
  readonly devices = signal<Device[]>([]);
  readonly error = signal('');
  readonly loading = signal(true);

  private readonly pieCanvas = viewChild<ElementRef<HTMLCanvasElement>>('pieCanvas');
  private readonly barCanvas = viewChild<ElementRef<HTMLCanvasElement>>('barCanvas');

  private pieChart: Chart | null = null;
  private barChart: Chart | null = null;

  readonly stats = computed<Record<string, unknown>>(() => {
    const devices = this.devices();
    const active = devices.filter((d) => (d.status ?? '').toLowerCase() === 'active').length;
    const error = devices.filter((d) => (d.status ?? '').toLowerCase() === 'error').length;
    const offline = devices.filter((d) => (d.status ?? '').toLowerCase() === 'offline').length;

    return {
      deviceCounts: devices.length,
      activeCount: active,
      errorCount: error,
      offlineCount: offline,
      RecUpdDevices: [...devices]
        .sort((a, b) => new Date(b.updatedDate).getTime() - new Date(a.updatedDate).getTime())
        .slice(0, 5)
        .map((d) => ({
          Name: d.name || '_',
          Status: d.status || (d.isActive ? 'active' : 'offline'),
          UpdatedDate: d.updatedDate || '_',
        })),
    };
  });

  readonly deviceStates = computed<CountedState[]>(() => {
    const counts = new Map<string, number>();
    for (const device of this.devices()) {
      const key = device.status || 'Unknown';
      counts.set(key, (counts.get(key) ?? 0) + 1);
    }
    return Array.from(counts, ([label, value]) => ({ label, value }));
  });

  readonly roleDeviceStates = computed<CountedState[]>(() =>
    this.roles().map((role) => ({
      label: role.name || `Role #${role.id}`,
      value: role.devices?.length ?? 0,
    })),
  );

  readonly recentDevices = computed<Device[]>(() => {
    const seen = new Set<number>();
    const unique = this.devices().filter((device) => {
      if (seen.has(device.id)) {
        return false;
      }
      seen.add(device.id);
      return true;
    });

    return unique
      .sort((a, b) => new Date(b.updatedDate).getTime() - new Date(a.updatedDate).getTime())
      .slice(0, 5);
  });

  constructor() {
    this.load();

    effect(() => {
      const states = this.deviceStates();
      const canvas = this.pieCanvas()?.nativeElement;
      if (canvas && states.length > 0) {
        this.renderPie(canvas, states);
      }
    });

    effect(() => {
      const states = this.roleDeviceStates();
      const canvas = this.barCanvas()?.nativeElement;
      if (canvas && states.length > 0) {
        this.renderBar(canvas, states);
      }
    });
  }

  statusLabel(device: Device): string {
    return device.status || (device.isActive ? 'active' : 'offline') || 'Unknown';
  }

  statusClass(device: Device): string {
    const status = this.statusLabel(device).toLowerCase();
    if (status === 'active' || status === 'enable') {
      return 'badge bg-success';
    }
    if (status === 'offline') {
      return 'badge bg-secondary';
    }
    if (status === 'error') {
      return 'badge bg-danger';
    }
    return 'badge bg-warning text-dark';
  }

  formatDate(value: string | null): string {
    if (!value) {
      return '_';
    }
    const date = new Date(value);
    return Number.isNaN(date.getTime()) ? '_' : date.toLocaleString();
  }

  private load(): void {
    this.loading.set(true);
    this.error.set('');

    forkJoin({
      users: this.api.get<User[]>('users'),
      roles: this.api.get<Role[]>('roles'),
      devices: this.api.get<Device[]>('devices'),
    }).subscribe({
      next: ({ users, roles, devices }) => {
        this.users.set(users);
        this.roles.set(roles);
        this.devices.set(devices);
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Load failed'));
        this.loading.set(false);
      },
    });
  }

  private renderPie(canvas: HTMLCanvasElement, states: CountedState[]): void {
    this.pieChart?.destroy();
    this.pieChart = new Chart(canvas, {
      type: 'pie',
      data: {
        labels: states.map((state) => state.label),
        datasets: [
          {
            data: states.map((state) => state.value),
            backgroundColor: states.map((state) => this.colorForStatus(state.label)),
            borderWidth: 1,
          },
        ],
      },
      options: {
        maintainAspectRatio: false,
        responsive: true,
        plugins: {
          legend: { position: 'bottom' },
        },
      },
    });
  }

  private renderBar(canvas: HTMLCanvasElement, states: CountedState[]): void {
    this.barChart?.destroy();
    this.barChart = new Chart(canvas, {
      type: 'bar',
      data: {
        labels: states.map((state) => state.label),
        datasets: [
          {
            label: 'Devices Number',
            data: states.map((state) => state.value),
            backgroundColor: '#0d6efd',
          },
        ],
      },
      options: {
        maintainAspectRatio: false,
        responsive: true,
        plugins: { legend: { display: false } },
        scales: { y: { beginAtZero: true, ticks: { precision: 0 } } },
      },
    });
  }

  private colorForStatus(status: string): string {
    const value = (status || '').toLowerCase();
    if (value === 'active') {
      return '#28a745';
    }
    if (value === 'offline') {
      return '#6c757d';
    }
    if (value === 'error') {
      return '#dc3545';
    }
    return '#ffc107';
  }
}
