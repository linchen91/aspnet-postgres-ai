import {
  AfterViewInit,
  Component,
  ElementRef,
  inject,
  OnDestroy,
  signal,
  viewChild,
} from '@angular/core';
import * as L from 'leaflet';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { extractErrorMessage } from '../../core/api-error';
import { Device } from '../../models/models';

const CAMERA_ICON = L.divIcon({
  className: '',
  iconSize: [38, 38],
  iconAnchor: [19, 19],
  popupAnchor: [0, -20],
  tooltipAnchor: [0, -14],
  html:
    '<svg xmlns="http://www.w3.org/2000/svg" width="38" height="38" viewBox="0 0 64 64" style="display:block">' +
    '<path fill="#3167ad" d="M60,10H49.656l-6.828-6.828C42.078,2.422,41.062,2,40,2H24c-1.062,0-2.078,0.422-2.828,1.172L14.344,10H4c-2.211,0-4,1.789-4,4v44c0,2.211,1.789,4,4,4h56c2.211,0,4-1.789,4-4V14C64,11.789,62.211,10,60,10z M32,50c-8.836,0-16-7.164-16-16s7.164-16,16-16s16,7.164,16,16S40.836,50,32,50z"/>' +
    '<circle fill="#3167ad" cx="32" cy="34" r="8"/></svg>',
});

@Component({
  selector: 'app-devices-map',
  templateUrl: './devices-map.html',
  styleUrl: './devices-map.scss',
})
export class DevicesMap implements AfterViewInit, OnDestroy {
  private readonly api = inject(ApiService);
  private readonly auth = inject(AuthService);
  private readonly mapContainer = viewChild<ElementRef<HTMLDivElement>>('mapContainer');

  readonly error = signal('');
  readonly showLive = signal(false);
  readonly liveUrl = signal('');

  private map: L.Map | null = null;
  private markerGroup: L.LayerGroup | null = null;

  ngAfterViewInit(): void {
    const container = this.mapContainer()?.nativeElement;
    if (!container) {
      return;
    }

    this.map = L.map(container, {
      center: [48.1402, 11.5583],
      zoom: 12,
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

    this.markerGroup = L.layerGroup().addTo(this.map);

    setTimeout(() => this.map?.invalidateSize(), 200);
    this.loadDevices();
  }

  ngOnDestroy(): void {
    this.map?.remove();
    this.map = null;
  }

  openLive(device: Device): void {
    const url = this.videoStreamOf(device);
    if (!url) {
      this.error.set('No Device Parameters (Params.VideoStream).');
      return;
    }
    this.liveUrl.set(url);
    this.showLive.set(true);
  }

  private loadDevices(): void {
    const account = this.auth.account();
    const params = account ? { userAccount: account } : undefined;

    this.api.get<Device[]>('devices', params).subscribe({
      next: (devices) => {
        const located = devices.filter(
          (device) =>
            typeof device.lat === 'number' &&
            Number.isFinite(device.lat) &&
            typeof device.lng === 'number' &&
            Number.isFinite(device.lng),
        );
        this.drawMarkers(located);
      },
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Failed to load devices'));
      },
    });
  }

  private drawMarkers(devices: Device[]): void {
    if (!this.map || !this.markerGroup) {
      return;
    }

    this.markerGroup.clearLayers();

    for (const device of devices) {
      const marker = L.marker([device.lat as number, device.lng as number], { icon: CAMERA_ICON });

      const tooltip =
        `<div class="small lh-sm">` +
        `<div><b>${this.escape(device.name || device.code)}</b></div>` +
        `<div>Type: ${this.escape(device.deviceType || 'Camera')}</div>` +
        `<div>State: ${device.isActive ? 'Online' : 'Offline'}</div>` +
        (device.status ? `<div>Status: ${this.escape(device.status)}</div>` : '') +
        `</div>`;
      marker.bindTooltip(tooltip, { direction: 'top', offset: [0, -18] });

      const popup = document.createElement('div');
      popup.className = 'device-popup';
      popup.innerHTML =
        `<div class="fw-bold mb-1">${this.escape(device.name || device.code)}</div>` +
        `<div class="mb-1">Type: ${this.escape(device.deviceType || 'Camera')}</div>` +
        `<div class="mb-1">Position: ${device.lat}, ${device.lng}</div>` +
        `<div class="mb-1">State: <span class="${device.isActive ? 'text-success' : 'text-danger'}">` +
        `${device.isActive ? 'Online' : 'Offline'}</span>` +
        (device.status ? ` <span class="ms-2 badge bg-secondary">${this.escape(device.status)}</span>` : '') +
        `</div>` +
        `<div class="d-flex justify-content-center mt-3">` +
        `<button type="button" class="btn btn-sm btn-outline-primary">▶ Live Stream</button>` +
        `</div>`;
      popup.querySelector('button')?.addEventListener('click', () => this.openLive(device));

      marker.bindPopup(popup);
      marker.addTo(this.markerGroup);
    }

    if (devices.length > 0 && this.map) {
      const bounds = L.latLngBounds(devices.map((device) => [device.lat as number, device.lng as number]));
      setTimeout(() => {
        this.map?.invalidateSize();
        this.map?.fitBounds(bounds, { padding: [40, 40] });
      }, 300);
    }
  }

  private videoStreamOf(device: Device): string {
    if (!device.params) {
      return '';
    }
    try {
      const parsed = JSON.parse(device.params) as { VideoStream?: string } | null;
      return parsed?.VideoStream ?? '';
    } catch {
      return '';
    }
  }

  private escape(value: string): string {
    return value
      .replaceAll('&', '&amp;')
      .replaceAll('<', '&lt;')
      .replaceAll('>', '&gt;')
      .replaceAll('"', '&quot;');
  }
}
