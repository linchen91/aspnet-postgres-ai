import { Component, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { AuthService } from '../../core/auth.service';
import { extractErrorMessage } from '../../core/api-error';

@Component({
  selector: 'app-login',
  imports: [FormsModule],
  templateUrl: './login.html',
  styleUrl: './login.scss',
})
export class Login {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);

  account = '';
  password = '';
  error = '';
  loading = false;

  constructor() {
    if (this.auth.isAuthenticated()) {
      void this.router.navigate(['/home']);
    }
  }

  submit(): void {
    this.error = '';
    if (!this.account.trim() || !this.password) {
      this.error = 'Please enter account and password.';
      return;
    }

    this.loading = true;
    this.auth.login(this.account.trim(), this.password).subscribe({
      next: () => {
        this.loading = false;
        void this.router.navigate(['/home']);
      },
      error: (error: unknown) => {
        this.loading = false;
        this.error = extractErrorMessage(error, 'Login failed, try again later');
      },
    });
  }
}
