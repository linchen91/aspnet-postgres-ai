import { inject, Injectable, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Router } from '@angular/router';
import { map, Observable, tap } from 'rxjs';
import { ConfigService } from './config.service';
import { LoginResponse, User } from '../models/models';

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly config = inject(ConfigService);
  private readonly router = inject(Router);

  private readonly tokenState = signal<string | null>(localStorage.getItem('token'));
  private readonly accountState = signal<string | null>(localStorage.getItem('account'));

  readonly token = this.tokenState.asReadonly();
  readonly account = this.accountState.asReadonly();
  readonly isAuthenticated = () => !!this.tokenState();

  login(account: string, password: string): Observable<User | null> {
    return this.http
      .post<LoginResponse>(`${this.config.apiBaseUrl()}auth/token`, { account, password })
      .pipe(
        tap((response) => {
          localStorage.setItem('token', response.accessToken);
          localStorage.setItem('account', account);
          this.tokenState.set(response.accessToken);
          this.accountState.set(account);
        }),
        map((response) => response.user ?? null),
      );
  }

  me(): Observable<User> {
    return this.http.get<User>(`${this.config.apiBaseUrl()}auth/me`);
  }

  setAccount(account: string): void {
    localStorage.setItem('account', account);
    this.accountState.set(account);
  }

  logout(redirect = true): void {
    localStorage.removeItem('token');
    localStorage.removeItem('account');
    this.tokenState.set(null);
    this.accountState.set(null);
    if (redirect) {
      void this.router.navigate(['/login']);
    }
  }
}
