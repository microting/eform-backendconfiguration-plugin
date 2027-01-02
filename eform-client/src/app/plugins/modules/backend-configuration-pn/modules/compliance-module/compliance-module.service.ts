import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';

export const ComplianceModuleMethods = {
  Status: 'api/backend-configuration-pn/compliance-module/status',
  LogbooksSwitch: 'api/backend-configuration-pn/compliance-module/logbooks-switch',
};

/** The compliance module's per-tenant switch (admin only). */
@Injectable({providedIn: 'root'})
export class ComplianceModuleService {
  private apiBaseService = inject(ApiBaseService);

  /** No toast: the route guard reads it, and a failure only means "off". */
  getStatus(): Observable<OperationDataResult<{enabled: boolean; logbooksEnabled?: boolean}>> {
    return this.apiBaseService.getNoToast(ComplianceModuleMethods.Status);
  }

  /** Turns the module on or off (first user only; the server answers 403 to anyone else). No toast: the settings page shows the result. */
  setStatus(enabled: boolean): Observable<OperationResult> {
    return this.apiBaseService.putNoToast(ComplianceModuleMethods.Status, {enabled});
  }

  /** The "Logbøger" switch (first user only, 403 otherwise; 404 while the module is off). No toast: the settings page shows the result. */
  setLogbooks(enabled: boolean): Observable<OperationResult> {
    return this.apiBaseService.putNoToast(ComplianceModuleMethods.LogbooksSwitch, {enabled});
  }
}
