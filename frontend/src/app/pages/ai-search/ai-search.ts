import {
  Component,
  ElementRef,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeHtml } from '@angular/platform-browser';
import { ApiService } from '../../core/api.service';
import { extractErrorMessage } from '../../core/api-error';

interface ChatMessage {
  role: 'user' | 'assistant';
  content: string;
  isHtml: boolean;
  safe?: SafeHtml;
}

interface SearchResponse {
  search?: string;
}

@Component({
  selector: 'app-ai-search',
  imports: [FormsModule],
  templateUrl: './ai-search.html',
  styleUrl: './ai-search.scss',
})
export class AiSearch {
  private readonly api = inject(ApiService);
  private readonly sanitizer = inject(DomSanitizer);
  private readonly chatEnd = viewChild<ElementRef<HTMLDivElement>>('chatEnd');

  readonly messages = signal<ChatMessage[]>([]);
  readonly loading = signal(false);
  readonly error = signal('');

  query = '';

  submit(): void {
    const trimmed = this.query.trim();
    if (!trimmed || this.loading()) {
      return;
    }

    this.messages.update((messages) => [
      ...messages,
      { role: 'user', content: trimmed, isHtml: false },
    ]);
    this.query = '';
    this.loading.set(true);
    this.error.set('');
    this.scrollToEnd();

    this.api.post<SearchResponse>('ai/search', { query: trimmed }).subscribe({
      next: (response) => {
        const answer = response.search || 'No response received.';
        this.messages.update((messages) => [
          ...messages,
          {
            role: 'assistant',
            content: answer,
            isHtml: true,
            safe: this.sanitizer.bypassSecurityTrustHtml(answer),
          },
        ]);
        this.loading.set(false);
        this.scrollToEnd();
      },
      error: (error: unknown) => {
        const message = extractErrorMessage(error, 'Request failed');
        this.error.set(message);
        this.messages.update((messages) => [
          ...messages,
          { role: 'assistant', content: `Error: ${message}`, isHtml: false },
        ]);
        this.loading.set(false);
        this.scrollToEnd();
      },
    });
  }

  onKeyDown(event: KeyboardEvent): void {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      this.submit();
    }
  }

  clear(): void {
    this.messages.set([]);
    this.error.set('');
  }

  private scrollToEnd(): void {
    setTimeout(() => {
      this.chatEnd()?.nativeElement.scrollIntoView({ behavior: 'smooth' });
    }, 0);
  }
}
