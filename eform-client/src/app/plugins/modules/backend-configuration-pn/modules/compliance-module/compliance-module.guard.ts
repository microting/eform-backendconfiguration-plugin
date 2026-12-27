import {inject} from '@angular/core';
import {CanActivateFn, Router} from '@angular/router';
import {catchError, map, of} from 'rxjs';
import {ComplianceModuleService} from './compliance-module.service';
import {ComplianceFeatureFlagsStore} from './services/compliance-feature-flags.store';

/**
 * The compliance module's pages open only while the module is on for this tenant (read fresh on every navigation).
 * Off, or a failed status call, sends the user to the start page: a tenant with the module off sees nothing new,
 * not even by URL. Runs after AuthGuard and IsAdminGuard. It also writes the module's feature flags (off unless the
 * status says otherwise).
 */
export const complianceModuleGuard: CanActivateFn = () => {
  const router = inject(Router);
  const flags = inject(ComplianceFeatureFlagsStore);
  const startPage = () => router.createUrlTree(['/']);
  return inject(ComplianceModuleService).getStatus().pipe(
    map(result => {
      const enabled = !!(result?.success && result.model?.enabled);
      flags.logbooks.set(enabled && !!result.model?.logbooksEnabled);
      return enabled ? true : startPage();
    }),
    catchError(() => {
      flags.logbooks.set(false);
      return of(startPage());
    }),
  );
};
