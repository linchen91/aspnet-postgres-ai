import { Component, inject, input, signal } from '@angular/core';
import { ApiService } from '../../core/api.service';
import { extractErrorMessage } from '../../core/api-error';

@Component({
  selector: 'app-ai-summary',
  templateUrl: './ai-summary.html',
  styleUrl: './ai-summary.scss',
})
export class AiSummary {
  private readonly api = inject(ApiService);

  readonly stats = input.required<Record<string, unknown>>();

  readonly loading = signal(false);
  readonly showModal = signal(false);
  readonly content = signal('');

  generate(): void {
    if (this.loading()) {
      return;
    }

    this.loading.set(true);
    this.api.post<unknown>('ai/summary', { stats: this.stats() }).subscribe({
      next: (response) => {
        this.content.set(this.normalize(response));
        this.loading.set(false);
        this.showModal.set(true);
      },
      error: (error: unknown) => {
        this.content.set(`Error: ${extractErrorMessage(error, 'Failed to generate summary')}`);
        this.loading.set(false);
        this.showModal.set(true);
      },
    });
  }

  close(): void {
    this.showModal.set(false);
  }

  private normalize(response: unknown): string {
    if (typeof response === 'string' && response.trim()) {
      return response;
    }

    if (response && typeof response === 'object') {
      const record = response as Record<string, unknown>;
      for (const key of ['summary', 'message', 'ai', 'text']) {
        const value = record[key];
        if (typeof value === 'string' && value.trim()) {
          return value;
        }
      }
      return JSON.stringify(response, null, 2);
    }

    return 'No summary available.';
  }
}
