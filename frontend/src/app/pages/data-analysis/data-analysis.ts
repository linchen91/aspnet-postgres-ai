import { Component, inject, signal } from '@angular/core';
import { ApiService } from '../../core/api.service';
import { extractErrorMessage } from '../../core/api-error';

const ACCEPT = '.csv,.tsv,.xls,.xlsx,.json,.jsonl,.ndjson,.parquet,.feather,.xml,.html,.htm,.pbix';

interface ReportResponse {
  html?: string;
}

@Component({
  selector: 'app-data-analysis',
  templateUrl: './data-analysis.html',
  styleUrl: './data-analysis.scss',
})
export class DataAnalysis {
  private readonly api = inject(ApiService);

  readonly accept = ACCEPT;
  readonly file = signal<File | null>(null);
  readonly loading = signal(false);
  readonly deepLoading = signal(false);
  readonly error = signal('');
  readonly reportHtml = signal('');
  readonly activeMode = signal<'' | 'normal' | 'deep'>('');

  onFileChange(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.file.set(input.files?.[0] ?? null);
    this.error.set('');
  }

  analyze(deep: boolean): void {
    const file = this.file();
    if (!file || this.loading()) {
      return;
    }

    this.loading.set(true);
    this.deepLoading.set(deep);
    this.activeMode.set(deep ? 'deep' : 'normal');
    this.error.set('');
    this.reportHtml.set('');

    const form = new FormData();
    form.append('file', file);

    const endpoint = deep ? 'ai/data/deep' : 'ai/data';
    this.api.postForm<ReportResponse>(endpoint, form).subscribe({
      next: (response) => {
        const html = response.html ?? '';
        if (!html) {
          this.error.set('No report HTML returned.');
        } else {
          this.reportHtml.set(html);
        }
        this.loading.set(false);
        this.deepLoading.set(false);
      },
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Request failed'));
        this.loading.set(false);
        this.deepLoading.set(false);
      },
    });
  }

  clear(): void {
    this.file.set(null);
    this.reportHtml.set('');
    this.error.set('');
    this.activeMode.set('');
  }

  buttonClass(mode: 'normal' | 'deep'): string {
    return this.activeMode() === mode ? 'btn btn-primary px-4' : 'btn btn-outline-primary px-4';
  }
}
