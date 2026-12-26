import { Routes } from '@angular/router';
import { authGuard } from './core/auth.guard';

export const routes: Routes = [
  {
    path: 'login',
    loadComponent: () => import('./pages/login/login').then((m) => m.Login),
  },
  {
    path: '',
    canActivate: [authGuard],
    loadComponent: () => import('./layout/shell/shell').then((m) => m.Shell),
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'home' },
      {
        path: 'home',
        loadComponent: () => import('./pages/home/home').then((m) => m.Home),
      },
      {
        path: 'users',
        loadComponent: () => import('./pages/users/users').then((m) => m.Users),
      },
      {
        path: 'roles',
        loadComponent: () => import('./pages/roles/roles').then((m) => m.Roles),
      },
      {
        path: 'devices',
        loadComponent: () => import('./pages/devices/devices').then((m) => m.Devices),
      },
      {
        path: 'devicesmap',
        loadComponent: () =>
          import('./pages/devices-map/devices-map').then((m) => m.DevicesMap),
      },
      {
        path: 'events',
        loadComponent: () => import('./pages/events/events').then((m) => m.Events),
      },
      {
        path: 'news',
        loadComponent: () => import('./pages/news/news').then((m) => m.News),
      },
      {
        path: 'ai/search',
        loadComponent: () => import('./pages/ai-search/ai-search').then((m) => m.AiSearch),
      },
      {
        path: 'ai/data',
        loadComponent: () =>
          import('./pages/data-analysis/data-analysis').then((m) => m.DataAnalysis),
      },
      {
        path: 'logs',
        loadComponent: () => import('./pages/logs/logs').then((m) => m.Logs),
      },
    ],
  },
  { path: '**', redirectTo: '' },
];
