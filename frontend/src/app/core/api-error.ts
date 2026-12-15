import { HttpErrorResponse } from '@angular/common/http';

export function extractErrorMessage(error: unknown, fallback = 'Operation failed'): string {
  if (error instanceof HttpErrorResponse) {
    if (error.status === 0) {
      return 'Cannot reach the API server. Is the backend running on http://localhost:5099?';
    }

    const body: unknown = error.error;
    if (typeof body === 'string' && body.trim()) {
      // ASP.NET may return an HTML error page; do not dump it into the UI.
      return body.trim().startsWith('<')
        ? `Request failed (${error.status} ${error.statusText})`
        : body;
    }

    if (body && typeof body === 'object') {
      const record = body as Record<string, unknown>;
      const detail = record['detail'] ?? record['message'] ?? record['title'] ?? record['error'];
      if (typeof detail === 'string' && detail.trim()) {
        return detail;
      }
    }

    if (error.status === 404) {
      return 'This endpoint is not available on the server yet.';
    }

    if (error.status === 401) {
      return 'Session expired. Please sign in again.';
    }

    if (error.status === 403) {
      return 'You do not have permission to perform this action.';
    }

    return error.statusText ? `${error.status} ${error.statusText}` : fallback;
  }

  if (error instanceof Error) {
    return error.message;
  }

  return fallback;
}
