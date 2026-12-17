import {inject} from '@angular/core';
import {CanActivateFn, Router} from '@angular/router';
import {catchError, map, of} from 'rxjs';
import {ComplianceModuleService} from './compliance-module.service';

/**
 * The compliance module's pages open only while the module is on for this tenant (read fresh on every navigation).
 * Off, or a failed status call, sends the user to the start page: a tenant with the module off sees nothing new,
 * not even by URL. Runs after AuthGuard and IsAdminGuard.
 */
export const complianceModuleGuard: CanActivateFn = () => {
  const router = inject(Router);
  const startPage = () => router.createUrlTree(['/']);
  return inject(ComplianceModuleService).getStatus().pipe(
    map(result => (result?.success && result.model?.enabled ? true : startPage())),
    catchError(() => of(startPage())),
  );
};
