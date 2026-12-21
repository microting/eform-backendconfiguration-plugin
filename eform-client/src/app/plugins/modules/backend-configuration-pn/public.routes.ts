import { Routes } from '@angular/router';

// Anonymous pages under /p, collected by the host's scripts/collect-public-routes.mjs.
export const PUBLIC_ROUTES: Routes = [
  {
    // The shared calendar: /p/kalender#<code>. The code stays in the fragment, so it never reaches a server log.
    path: 'kalender',
    loadChildren: () =>
      import('./public/shared-calendar/shared-calendar-public.module').then(m => m.SharedCalendarPublicModule),
  },
];
