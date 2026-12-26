import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, throwError } from 'rxjs';
import { AuthService } from './auth.service';

export const authInterceptor: HttpInterceptorFn = (request, next) => {
  if (request.url.includes('auth/token')) {
    return next(request);
  }

  const auth = inject(AuthService);
  const token = auth.token();
  const authorized = token
    ? request.clone({ setHeaders: { Authorization: `Bearer ${token}` } })
    : request;

  return next(authorized).pipe(
    catchError((error: unknown) => {
      if (error instanceof HttpErrorResponse && error.status === 401) {
        // Clear the in-memory auth signal as well, otherwise the login page
        // (or authGuard) still sees the stale token and redirects back to /home,
        // causing an endless loop of failing API requests.
        if (auth.token()) {
          auth.logout();
        }
      }
      return throwError(() => error);
    }),
  );
};
