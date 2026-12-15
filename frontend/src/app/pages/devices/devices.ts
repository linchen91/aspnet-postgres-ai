import { Component, inject, OnInit, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';
import { ApiService } from '../../core/api.service';
import { AuthService } from '../../core/auth.service';
import { extractErrorMessage } from '../../core/api-error';
import { Device, DeviceForm, DeviceSave } from '../../models/models';

const EMPTY_FORM: DeviceForm = {
  id: null,
  code: '',
  name: '',
  deviceType: 'camera',
  params: '',
  lat: '',
  lng: '',
  isActive: true,
  status: 'active',
};

interface TrafficResponse {
  image_base64?: string;
  vehicles?: number;
}

@Component({
  selector: 'app-devices',
  imports: [FormsModule],
  templateUrl: './devices.html',
  styleUrl: './devices.scss',
})
export class Devices implements OnInit {
  private readonly api = inject(ApiService);
  private readonly auth = inject(AuthService);
  private readonly sanitizer = inject(DomSanitizer);

  readonly devices = signal<Device[]>([]);
  readonly error = signal('');

  readonly showLive = signal(false);
  readonly showMap = signal(false);
  readonly showTraffic = signal(false);

  readonly videoUrl = signal('');
  readonly mapUrl = signal<SafeResourceUrl | null>(null);

  readonly trafficImg = signal('');
  readonly trafficCount = signal(0);
  readonly trafficLoading = signal(false);
  readonly trafficError = signal('');

  form: DeviceForm = { ...EMPTY_FORM };

  ngOnInit(): void {
    this.loadDevices();
  }

  submit(): void {
    this.error.set('');
    if (!this.form.code.trim() || !this.form.name.trim()) {
      this.error.set('Please enter Code and Name.');
      return;
    }

    const body: DeviceSave = {
      code: this.form.code.trim(),
      name: this.form.name.trim(),
      deviceType: this.form.deviceType.trim(),
      params: this.form.params,
      lat: this.parseNullableNumber(this.form.lat),
      lng: this.parseNullableNumber(this.form.lng),
      isActive: this.form.isActive,
      status: this.form.status.trim(),
    };

    const request = this.form.id
      ? this.api.put<Device>(`devices/${this.form.id}`, body)
      : this.api.post<Device>('devices', body);

    request.subscribe({
      next: () => {
        this.form = { ...EMPTY_FORM };
        this.loadDevices();
      },
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Operation failed'));
      },
    });
  }

  edit(device: Device): void {
    this.form = {
      id: device.id,
      code: device.code,
      name: device.name ?? '',
      deviceType: device.deviceType ?? 'camera',
      params: device.params ?? '',
      lat: device.lat === null ? '' : String(device.lat),
      lng: device.lng === null ? '' : String(device.lng),
      isActive: device.isActive,
      status: device.status ?? 'active',
    };
  }

  remove(device: Device): void {
    if (!window.confirm('Are you sure to delete the device?')) {
      return;
    }

    this.error.set('');
    this.api.delete<unknown>(`devices/${device.id}`).subscribe({
      next: () => this.loadDevices(),
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Delete failed'));
      },
    });
  }

  openLive(device: Device): void {
    const url = this.videoStreamOf(device);
    if (!url) {
      this.error.set('No video stream URL found for this device.');
      return;
    }
    this.videoUrl.set(url);
    this.showLive.set(true);
  }

  openMap(device: Device): void {
    if (device.lat === null || device.lng === null) {
      this.error.set('This device has no position.');
      return;
    }
    const url = `https://www.google.de/maps?q=${device.lat},${device.lng}&output=embed`;
    this.mapUrl.set(this.sanitizer.bypassSecurityTrustResourceUrl(url));
    this.showMap.set(true);
  }

  openTraffic(device: Device): void {
    const url = this.videoStreamOf(device);
    if (!url) {
      this.error.set('No video stream URL found for this device.');
      return;
    }

    this.trafficImg.set('');
    this.trafficError.set('');
    this.trafficCount.set(0);
    this.showTraffic.set(true);
    this.trafficLoading.set(true);

    this.api.post<TrafficResponse>('ai/traffic/cars', { url }).subscribe({
      next: (response) => {
        const image = response.image_base64 ?? '';
        this.trafficImg.set(this.asImageSource(image));
        this.trafficCount.set(response.vehicles ?? 0);
        this.trafficLoading.set(false);
      },
      error: (error: unknown) => {
        this.trafficError.set(extractErrorMessage(error, 'Failed to analyze traffic'));
        this.trafficLoading.set(false);
      },
    });
  }

  private loadDevices(): void {
    const account = this.auth.account();
    const params = account ? { userAccount: account } : undefined;

    this.api.get<Device[]>('devices', params).subscribe({
      next: (devices) => this.devices.set(devices),
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Failed to load devices'));
      },
    });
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

  private parseNullableNumber(value: string): number | null {
    if (value === null || value === undefined || value.trim() === '') {
      return null;
    }
    const parsed = Number(value);
    return Number.isNaN(parsed) ? null : parsed;
  }

  private asImageSource(value: string): string {
    if (!value) {
      return '';
    }
    return value.startsWith('data:') || value.startsWith('http') ? value : `data:image/jpeg;base64,${value}`;
  }
}
