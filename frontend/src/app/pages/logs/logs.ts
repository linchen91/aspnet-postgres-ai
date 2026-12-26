import {
  Component,
  computed,
  effect,
  ElementRef,
  inject,
  OnDestroy,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../../core/api.service';
import { ConfigService } from '../../core/config.service';
import { extractErrorMessage } from '../../core/api-error';
import { parseLogLine, prettyBody, ParsedLogLine } from './log-parser';

const MAX_LINES = 2000;
const INITIAL_LINES = 200;

interface LogFileInfo {
  name: string;
  size: number;
  modified?: string;
  current: boolean;
}

interface LogFilesResponse {
  current?: string;
  files?: LogFileInfo[];
}

interface LogEntry {
  id: number;
  raw: string;
  parsed: ParsedLogLine;
}

const LEVEL_CLASS: Record<string, string> = {
  DEBUG: 'badge text-bg-secondary',
  INFO: 'badge text-bg-info',
  WARNING: 'badge text-bg-warning',
  ERROR: 'badge text-bg-danger',
  CRITICAL: 'badge text-bg-danger',
};

const OUTPUT_CLASS: Record<string, string> = {
  STDOUT: 'badge text-bg-secondary',
  STDERR: 'badge text-bg-danger',
};

@Component({
  selector: 'app-logs',
  imports: [FormsModule],
  templateUrl: './logs.html',
  styleUrl: './logs.scss',
})
export class Logs implements OnDestroy {
  private readonly api = inject(ApiService);
  private readonly config = inject(ConfigService);
  private readonly scrollRef = viewChild<ElementRef<HTMLDivElement>>('logViewer');

  readonly files = signal<LogFileInfo[]>([]);
  readonly file = signal('current');
  readonly streamFile = signal('');
  readonly entries = signal<LogEntry[]>([]);
  readonly live = signal(true);
  readonly connected = signal(false);
  readonly error = signal('');
  readonly filter = signal('');
  readonly autoScroll = signal(true);
  readonly expanded = signal<number | null>(null);

  readonly visible = computed(() => {
    const needle = this.filter().trim().toLowerCase();
    const all = this.entries();
    if (!needle) {
      return all;
    }
    return all.filter((entry) => entry.raw.toLowerCase().includes(needle));
  });

  readonly currentName = computed(
    () => this.files().find((f) => f.current)?.name ?? '',
  );

  private seq = 0;
  private controller: AbortController | null = null;
  private streamGeneration = 0;

  constructor() {
    this.loadFiles();
    this.startStream();

    effect(() => {
      // Re-run whenever new entries arrive or auto-scroll is toggled.
      this.entries();
      if (!this.autoScroll()) {
        return;
      }
      setTimeout(() => {
        const el = this.scrollRef()?.nativeElement;
        if (el && this.autoScroll()) {
          el.scrollTop = el.scrollHeight;
        }
      }, 0);
    });
  }

  ngOnDestroy(): void {
    this.stopStream();
  }

  loadFiles(): void {
    this.api.get<LogFilesResponse>('logs/files').subscribe({
      next: (response) => {
        this.files.set(Array.isArray(response.files) ? response.files : []);
      },
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Failed to list log files'));
      },
    });
  }

  onFileChange(value: string): void {
    this.expanded.set(null);
    this.error.set('');
    this.file.set(value);
    this.streamFile.set('');
    if (this.live()) {
      this.startStream();
    }
  }

  toggleLive(): void {
    this.error.set('');
    const next = !this.live();
    this.live.set(next);
    if (next) {
      this.startStream();
    } else {
      this.stopStream();
    }
  }

  clearEntries(): void {
    this.entries.set([]);
    this.expanded.set(null);
  }

  toggleExpanded(id: number): void {
    this.expanded.update((current) => (current === id ? null : id));
  }

  statusBadgeClass(): string {
    if (!this.live()) {
      return 'badge text-bg-warning text-dark';
    }
    return this.connected() ? 'badge text-bg-success' : 'badge text-bg-secondary';
  }

  statusLabel(): string {
    if (!this.live()) {
      return 'paused';
    }
    return this.connected() ? 'live' : 'connecting…';
  }

  statusClass(status: number): string {
    if (!status) {
      return 'badge text-bg-secondary';
    }
    if (status >= 500) {
      return 'badge text-bg-danger';
    }
    if (status >= 400) {
      return 'badge text-bg-warning';
    }
    if (status >= 300) {
      return 'badge text-bg-info';
    }
    return 'badge text-bg-success';
  }

  methodClass(method: string): string {
    switch ((method || '').toUpperCase()) {
      case 'GET':
        return 'badge text-bg-primary';
      case 'POST':
        return 'badge text-bg-success';
      case 'PUT':
      case 'PATCH':
        return 'badge text-bg-warning';
      case 'DELETE':
        return 'badge text-bg-danger';
      default:
        return 'badge text-bg-secondary';
    }
  }

  badgeClass(line: ParsedLogLine): string {
    if (line.kind === 'log') {
      return LEVEL_CLASS[line.level] ?? 'badge text-bg-secondary';
    }
    return OUTPUT_CLASS[line.stream] ?? 'badge text-bg-secondary';
  }

  messageClass(line: ParsedLogLine): string {
    if (line.kind === 'output') {
      return line.stream === 'STDERR' ? ' log-msg-error' : '';
    }
    if (line.level === 'ERROR' || line.level === 'CRITICAL') {
      return ' log-msg-error';
    }
    if (line.level === 'WARNING') {
      return ' log-msg-warn';
    }
    return '';
  }

  formatSize(bytes: number): string {
    if (!bytes) {
      return '0 B';
    }
    if (bytes < 1024) {
      return `${bytes} B`;
    }
    if (bytes < 1024 * 1024) {
      return `${(bytes / 1024).toFixed(1)} KB`;
    }
    return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
  }

  pretty(text: string | undefined): string {
    return prettyBody(text ?? '');
  }

  private toEntry(raw: string): LogEntry {
    this.seq += 1;
    return { id: this.seq, raw, parsed: parseLogLine(raw) };
  }

  private stopStream(): void {
    this.streamGeneration += 1;
    this.controller?.abort();
    this.controller = null;
    this.connected.set(false);
  }

  private startStream(): void {
    this.stopStream();
    if (!this.live()) {
      return;
    }

    const controller = new AbortController();
    this.controller = controller;
    const generation = this.streamGeneration;
    void this.runStream(controller, generation);
  }

  private async runStream(controller: AbortController, generation: number): Promise<void> {
    const params = new URLSearchParams({ file: this.file(), lines: String(INITIAL_LINES) });
    const token = localStorage.getItem('token') ?? '';

    try {
      const response = await fetch(`${this.config.apiBaseUrl()}logs/stream?${params}`, {
        headers: { Authorization: `Bearer ${token}` },
        cache: 'no-store',
        signal: controller.signal,
      });
      if (!response.ok || !response.body) {
        const detail = await response.text().catch(() => '');
        throw new Error(
          `Stream failed: HTTP ${response.status}${detail ? ` — ${detail}` : ''}`,
        );
      }

      if (generation !== this.streamGeneration) {
        return;
      }
      this.connected.set(true);

      const reader = response.body.getReader();
      const decoder = new TextDecoder();
      let buffer = '';

      for (;;) {
        const { value, done } = await reader.read();
        if (done) {
          break;
        }
        buffer = (buffer + decoder.decode(value, { stream: true })).replace(/\r\n/g, '\n');
        let sep = buffer.indexOf('\n\n');
        while (sep >= 0) {
          const frame = buffer.slice(0, sep);
          buffer = buffer.slice(sep + 2);
          if (generation === this.streamGeneration && this.live()) {
            this.handleFrame(frame);
          }
          sep = buffer.indexOf('\n\n');
        }
      }

      if (generation === this.streamGeneration) {
        this.connected.set(false);
      }
    } catch (error: unknown) {
      if (
        generation !== this.streamGeneration ||
        (error instanceof DOMException && error.name === 'AbortError')
      ) {
        return;
      }
      this.connected.set(false);
      this.error.set(error instanceof Error ? error.message : 'Live stream failed');
    }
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

    let payload: { file?: string; lines?: string[] };
    try {
      payload = JSON.parse(data.join('\n')) as { file?: string; lines?: string[] };
    } catch {
      return;
    }

    if (event === 'init') {
      this.streamFile.set(payload.file || '');
      this.entries.set((payload.lines || []).map((raw) => this.toEntry(raw)));
    } else if (event === 'lines') {
      if (payload.file) {
        this.streamFile.set(payload.file);
      }
      if (payload.lines?.length) {
        this.entries.update((prev) => {
          const next = prev.concat(payload.lines!.map((raw) => this.toEntry(raw)));
          return next.length > MAX_LINES ? next.slice(next.length - MAX_LINES) : next;
        });
      }
    } else if (event === 'rotate' || event === 'reset') {
      this.streamFile.set(payload.file || '');
      this.entries.set([]);
    }
  }
}
