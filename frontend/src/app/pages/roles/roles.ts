import { Component, inject, OnInit, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { forkJoin } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { extractErrorMessage } from '../../core/api-error';
import { Device, Role, RoleForm, RoleSave } from '../../models/models';

const EMPTY_FORM: RoleForm = { id: null, name: '', deviceIds: [] };

@Component({
  selector: 'app-roles',
  imports: [FormsModule],
  templateUrl: './roles.html',
  styleUrl: './roles.scss',
})
export class Roles implements OnInit {
  private readonly api = inject(ApiService);

  readonly roles = signal<Role[]>([]);
  readonly devices = signal<Device[]>([]);
  readonly error = signal('');

  form: RoleForm = { ...EMPTY_FORM };

  ngOnInit(): void {
    forkJoin({
      roles: this.api.get<Role[]>('roles'),
      devices: this.api.get<Device[]>('devices'),
    }).subscribe({
      next: ({ roles, devices }) => {
        this.roles.set(roles);
        this.devices.set(devices);
      },
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Failed to load data'));
      },
    });
  }

  submit(): void {
    this.error.set('');
    if (!this.form.name.trim()) {
      this.error.set('Role name is required.');
      return;
    }

    const body: RoleSave = {
      name: this.form.name.trim(),
      deviceIds: [...this.form.deviceIds],
    };

    const request = this.form.id
      ? this.api.put<Role>(`roles/${this.form.id}`, body)
      : this.api.post<Role>('roles', body);

    request.subscribe({
      next: () => {
        this.form = { ...EMPTY_FORM };
        this.reloadRoles();
      },
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Operation failed'));
      },
    });
  }

  edit(role: Role): void {
    this.form = {
      id: role.id,
      name: role.name,
      deviceIds: (role.devices ?? []).map((device) => device.id),
    };
  }

  remove(role: Role): void {
    if (!window.confirm('Are you sure to delete the role?')) {
      return;
    }

    this.error.set('');
    this.api.delete<unknown>(`roles/${role.id}`).subscribe({
      next: () => this.reloadRoles(),
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Delete failed'));
      },
    });
  }

  deviceNames(role: Role): string {
    const names = (role.devices ?? []).map((device) => device.name || device.code);
    return names.length > 0 ? names.join('; ') : '';
  }

  private reloadRoles(): void {
    this.api.get<Role[]>('roles').subscribe({
      next: (roles) => this.roles.set(roles),
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Failed to refresh roles'));
      },
    });
  }
}
