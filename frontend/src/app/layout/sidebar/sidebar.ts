import { Component, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { AuthService } from '../../core/auth.service';
import { ApiService } from '../../core/api.service';
import { EventsService } from '../../core/events.service';
import { extractErrorMessage } from '../../core/api-error';
import { User, UserUpdate } from '../../models/models';

interface AccountForm {
  id: number | null;
  account: string;
  name: string;
  email: string;
  pwd: string;
}

const EMPTY_FORM: AccountForm = {
  id: null,
  account: '',
  name: '',
  email: '',
  pwd: '',
};

@Component({
  selector: 'app-sidebar',
  imports: [RouterLink, RouterLinkActive, FormsModule],
  templateUrl: './sidebar.html',
  styleUrl: './sidebar.scss',
})
export class SidebarComponent {
  private readonly auth = inject(AuthService);
  private readonly api = inject(ApiService);
  private readonly events = inject(EventsService);

  readonly account = this.auth.account;
  readonly hasUnread = this.events.hasUnread;

  showModal = false;
  loadingUser = false;
  saving = false;
  error = '';
  savedMessage = '';

  form: AccountForm = { ...EMPTY_FORM };

  openEditModal(): void {
    if (this.loadingUser) {
      return;
    }

    this.error = '';
    this.savedMessage = '';
    this.loadingUser = true;

    this.auth.me().subscribe({
      next: (user: User) => {
        this.form = {
          id: user.id,
          account: user.account,
          name: user.name ?? '',
          email: user.email ?? '',
          pwd: '',
        };
        this.showModal = true;
        this.loadingUser = false;
      },
      error: (error: unknown) => {
        this.loadingUser = false;
        this.error = extractErrorMessage(error, 'Load account failed');
      },
    });
  }

  closeModal(): void {
    if (!this.saving) {
      this.showModal = false;
    }
  }

  save(): void {
    if (this.form.id === null || this.saving) {
      return;
    }

    this.error = '';
    this.saving = true;

    const data: UserUpdate = {
      account: this.form.account.trim(),
      name: this.form.name.trim(),
      email: this.form.email.trim(),
    };
    if (this.form.pwd) {
      data.pwd = this.form.pwd;
    }

    this.api.put<User>(`users/${this.form.id}`, data).subscribe({
      next: (user) => {
        this.saving = false;
        this.showModal = false;
        if (this.account() !== user.account) {
          this.auth.setAccount(user.account);
        }
      },
      error: (error: unknown) => {
        this.saving = false;
        this.error = extractErrorMessage(error, 'Save failed');
      },
    });
  }

  logout(): void {
    this.auth.logout();
  }
}
