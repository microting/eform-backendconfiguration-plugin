import {Injectable, signal} from '@angular/core';

/**
 * The compliance module's client-side feature flags, written by complianceModuleGuard after its status call. It has
 * no dependencies, so every component may inject it without a new provider; until the guard writes it every flag is
 * off, and a page with a flag off shows exactly what it showed before the flag existed.
 */
@Injectable({providedIn: 'root'})
export class ComplianceFeatureFlagsStore {
  /** Phase 10 (Logbog): the module and the tenant's logbook switch are on. */
  readonly logbooks = signal(false);
}
