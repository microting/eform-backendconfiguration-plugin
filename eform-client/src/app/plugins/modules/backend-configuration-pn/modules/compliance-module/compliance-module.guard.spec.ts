import {describe, it, expect, vi} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {ActivatedRouteSnapshot, Router, RouterStateSnapshot, UrlTree} from '@angular/router';
import {Observable, firstValueFrom, of, throwError} from 'rxjs';
import {ComplianceModuleService} from './compliance-module.service';
import {complianceModuleGuard} from './compliance-module.guard';

function runGuard(status: Observable<unknown>) {
  const startPage = {} as UrlTree;
  const router = {createUrlTree: vi.fn().mockReturnValue(startPage)};
  const getStatus = vi.fn().mockReturnValue(status);
  TestBed.configureTestingModule({
    providers: [
      {provide: Router, useValue: router},
      {provide: ComplianceModuleService, useValue: {getStatus}},
    ],
  });
  const result = TestBed.runInInjectionContext(
    () => complianceModuleGuard({} as ActivatedRouteSnapshot, {} as RouterStateSnapshot)) as Observable<boolean | UrlTree>;
  return {result, router, startPage, getStatus};
}

describe('complianceModuleGuard', () => {
  it('lets the route through when enabled is true', async () => {
    const {result, router, getStatus} = runGuard(of({success: true, message: '', model: {enabled: true}}));
    expect(await firstValueFrom(result)).toBe(true);
    expect(getStatus).toHaveBeenCalledTimes(1);
    expect(router.createUrlTree).not.toHaveBeenCalled();
  });

  it('redirects to the start page when enabled is false', async () => {
    const {result, router, startPage} = runGuard(of({success: true, message: '', model: {enabled: false}}));
    expect(await firstValueFrom(result)).toBe(startPage);
    expect(router.createUrlTree).toHaveBeenCalledWith(['/']);
  });

  it('redirects to the start page when the status call fails', async () => {
    const {result, router, startPage} = runGuard(throwError(() => new Error('500')));
    expect(await firstValueFrom(result)).toBe(startPage);
    expect(router.createUrlTree).toHaveBeenCalledWith(['/']);
  });

  it('redirects to the start page when the status call answers unsuccessfully', async () => {
    const {result, startPage} = runGuard(of({success: false, message: 'refused', model: null}));
    expect(await firstValueFrom(result)).toBe(startPage);
  });
});
