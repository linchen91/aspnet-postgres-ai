import { Component, inject, OnInit, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { forkJoin } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { extractErrorMessage } from '../../core/api-error';
import {
  Role,
  User,
  UserCreate,
  UserForm,
  UserUpdate,
} from '../../models/models';

const EMPTY_FORM: UserForm = {
  id: null,
  account: '',
  pwd: '',
  name: '',
  email: '',
  roleId: 1,
  isActive: true,
};

@Component({
  selector: 'app-users',
  imports: [FormsModule],
  templateUrl: './users.html',
  styleUrl: './users.scss',
})
export class Users implements OnInit {
  private readonly api = inject(ApiService);

  readonly users = signal<User[]>([]);
  readonly roles = signal<Role[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');

  form: UserForm = { ...EMPTY_FORM };

  ngOnInit(): void {
    forkJoin({
      users: this.api.get<User[]>('users'),
      roles: this.api.get<Role[]>('roles'),
    }).subscribe({
      next: ({ users, roles }) => {
        this.users.set(users);
        this.roles.set(roles);
        this.form.roleId = roles[0]?.id ?? 1;
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Failed to load data'));
        this.loading.set(false);
      },
    });
  }

  submit(): void {
    this.error.set('');
    if (!this.form.account.trim()) {
      this.error.set('Account is required.');
      return;
    }

    const body: UserCreate & UserUpdate = {
      account: this.form.account.trim(),
      name: this.form.name.trim(),
      email: this.form.email.trim(),
      roleId: this.form.roleId,
      isActive: this.form.isActive,
    };
    if (this.form.pwd) {
      body.pwd = this.form.pwd;
    }

    const request = this.form.id
      ? this.api.put<User>(`users/${this.form.id}`, body)
      : this.api.post<User>('users', body);

    request.subscribe({
      next: () => {
        this.form = { ...EMPTY_FORM, roleId: this.roles()[0]?.id ?? 1 };
        this.reloadUsers();
      },
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Operation failed'));
      },
    });
  }

  edit(user: User): void {
    this.form = {
      id: user.id,
      account: user.account,
      pwd: '',
      name: user.name ?? '',
      email: user.email ?? '',
      roleId: user.roleId,
      isActive: user.isActive,
    };
  }

  remove(user: User): void {
    if (!window.confirm('Are you sure to delete the user?')) {
      return;
    }

    this.error.set('');
    this.api.delete<unknown>(`users/${user.id}`).subscribe({
      next: () => this.reloadUsers(),
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Delete failed'));
      },
    });
  }

  roleName(roleId: number): string {
    return this.roles().find((role) => role.id === roleId)?.name ?? String(roleId);
  }

  private reloadUsers(): void {
    this.api.get<User[]>('users').subscribe({
      next: (users) => this.users.set(users),
      error: (error: unknown) => {
        this.error.set(extractErrorMessage(error, 'Failed to refresh users'));
      },
    });
  }
}
