import { Injectable, signal } from '@angular/core';
import { AppConfig } from '../models/models';

const DEFAULTS: AppConfig = {
  apiBaseUrl: '/api/',
  appTitle: 'Agent Control System',
};

@Injectable({ providedIn: 'root' })
export class ConfigService {
  private readonly config = signal<AppConfig>(DEFAULTS);

  readonly apiBaseUrl = () => this.normalize(this.config().apiBaseUrl);
  readonly appTitle = () => this.config().appTitle;

  async load(): Promise<void> {
    try {
      const response = await fetch('config.json', { cache: 'no-store' });
      if (!response.ok) {
        return;
      }
      const data = (await response.json()) as Partial<AppConfig>;
      this.config.set({
        apiBaseUrl: data.apiBaseUrl ?? DEFAULTS.apiBaseUrl,
        appTitle: data.appTitle ?? DEFAULTS.appTitle,
      });
    } catch {
      // Keep the defaults when config.json cannot be read.
    }
  }

  private normalize(url: string): string {
    return url.endsWith('/') ? url : `${url}/`;
  }
}
