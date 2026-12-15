import {
  Component,
  computed,
  ElementRef,
  inject,
  OnDestroy,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import * as L from 'leaflet';
import { ApiService } from '../../core/api.service';
import { extractErrorMessage } from '../../core/api-error';
import { NewsMessage, NewsResponse } from '../../models/models';

const POSITION_ICON = L.divIcon({
  className: '',
  iconSize: [28, 40],
  iconAnchor: [14, 40],
  popupAnchor: [0, -40],
  tooltipAnchor: [0, -36],
  html:
    '<div style="margin:0;padding:0;width:28px;height:40px;line-height:0">' +
    '<svg xmlns="http://www.w3.org/2000/svg" width="28" height="40" viewBox="0 0 28 40" style="display:block">' +
    '<path fill="#e53935" d="M14 0C6.3 0 0 6.3 0 14c0 10.5 14 26 14 26s14-15.5 14-26C28 6.3 21.7 0 14 0z"/>' +
    '<circle fill="#fff" cx="14" cy="14" r="5"/></svg></div>',
});

const VISUALIZATION_BADGES: Record<string, { label: string; className: string }> = {
  stau: { label: 'Stau', className: 'text-bg-danger' },
  unfall: { label: 'Unfall', className: 'text-bg-warning text-dark' },
  vorsicht: { label: 'Vorsicht', className: 'text-bg-info text-dark' },
  engstelle: { label: 'Engstelle', className: 'text-bg-secondary' },
  verbot_fahrzeuge: { label: 'Verbot', className: 'text-bg-dark' },
  baustelle: { label: 'Baustelle', className: 'text-bg-primary' },
  info: { label: 'Info', className: 'text-bg-light text-dark' },
};

const CATEGORY_LABELS: Record<string, string> = {
  gefahren: 'Gefahrenmeldungen',
  autobahnen: 'Autobahnen',
  strassen: 'Bundes-/Staatsstraßen',
  stadt_gemeinde_region: 'Städte/Gemeinden',
  ausland_grenzen: 'Ausland',
  warnmeldungen: 'Allg. Warnungen',
};

@Component({
  selector: 'app-news',
  imports: [FormsModule],
  templateUrl: './news.html',
  styleUrl: './news.scss',
})
export class News implements OnDestroy {
  private readonly api = inject(ApiService);
  private readonly mapContainer = viewChild<ElementRef<HTMLDivElement>>('newsMap');

  readonly messages = signal<NewsMessage[]>([]);
  readonly summary = signal('');
  readonly timestamp = signal('');
  readonly loading = signal(false);
  readonly error = signal('');
  readonly filterCategory = signal('all');

  readonly showMap = signal(false);
  readonly selected = signal<NewsMessage | null>(null);

  private map: L.Map | null = null;

  readonly categories = computed(() => {
    const ids = [...new Set(this.messages().map((message) => message.category_id))];
    return ids.map((id) => ({ id, label: CATEGORY_LABELS[id] ?? id }));
  });

  readonly filtered = computed(() => {
    const category = this.filterCategory();
    return category === 'all'
      ? this.messages()
      : this.messages().filter((message) => message.category_id === category);
  });

  constructor() {
    this.fetchNews(false);
  }

  ngOnDestroy(): void {
    this.destroyMap();
  }

  fetchNews(force: boolean): void {
    this.loading.set(true);
    this.error.set('');

    const params = force ? { force: true, _t: Date.now() } : undefined;
    this.api.get<NewsResponse>('news', params).subscribe({
      next: (response) => {
        this.messages.set(response.messages ?? []);
        this.summary.set(response.summary ?? '');
        this.timestamp.set(response.timestamp ?? '');
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Failed to load news'));
        this.loading.set(false);
      },
    });
  }

  badge(message: NewsMessage): { label: string; className: string } {
    return VISUALIZATION_BADGES[message.visualization] ?? {
      label: message.visualization,
      className: 'text-bg-secondary',
    };
  }

  hasCoords(message: NewsMessage): boolean {
    return (
      typeof message.lat === 'number' &&
      typeof message.lon === 'number' &&
      (message.lat !== 0 || message.lon !== 0)
    );
  }

  openMap(message: NewsMessage): void {
    if (!this.hasCoords(message)) {
      return;
    }
    this.selected.set(message);
    this.showMap.set(true);
    setTimeout(() => this.initMap(message), 120);
  }

  closeMap(): void {
    this.showMap.set(false);
    this.destroyMap();
  }

  private initMap(message: NewsMessage): void {
    this.destroyMap();
    const container = this.mapContainer()?.nativeElement;
    if (!container) {
      return;
    }

    this.map = L.map(container, {
      center: [48.14, 11.56],
      zoom: 6,
      scrollWheelZoom: true,
    });

    const street = L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', {
      attribution: '&copy; OpenStreetMap contributors',
    });
    const satellite = L.tileLayer(
      'https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}',
      { attribution: '&copy; Esri, Maxar, Earthstar Geographics' },
    );

    street.addTo(this.map);
    L.control.layers({ Street: street, Satellite: satellite }, undefined, { position: 'topright' }).addTo(this.map);

    const marker = L.marker([message.lat, message.lon], { icon: POSITION_ICON }).addTo(this.map);
    marker.bindTooltip(
      `<div class="small lh-sm"><div><b>${this.escape(message.headline)}</b></div>` +
        `<div>${this.escape(message.category)}</div><div>${this.escape(message.time)}</div></div>`,
      { direction: 'top', offset: [0, -30] },
    );
    marker.bindPopup(
      `<div class="news-popup"><div class="fw-bold mb-1">${this.escape(message.headline)}</div>` +
        `<div class="mb-1"><small>${this.escape(message.description)}</small></div>` +
        `<div class="text-muted">${this.escape(message.time)}</div></div>`,
    );

    const lat = message.lat;
    const lon = message.lon;
    setTimeout(() => {
      if (!this.map) {
        return;
      }
      this.map.invalidateSize();
      const point: L.LatLngTuple = [lat, lon];
      this.map.fitBounds(L.latLngBounds([point]), { padding: [40, 40], maxZoom: 13 });
    }, 200);
  }

  private destroyMap(): void {
    this.map?.remove();
    this.map = null;
  }

  private escape(value: string): string {
    return (value ?? '')
      .replaceAll('&', '&amp;')
      .replaceAll('<', '&lt;')
      .replaceAll('>', '&gt;')
      .replaceAll('"', '&quot;');
  }
}
