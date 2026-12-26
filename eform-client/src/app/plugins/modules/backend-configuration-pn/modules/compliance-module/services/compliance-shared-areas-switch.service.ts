import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  SharedAreasSwitchModel,
  SharedAreasSwitchPreviewListModel,
  SharedAreasSwitchRunModel,
} from '../models/compliance-shared-areas-switch.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of SharedAreasSwitchController.cs. */
export const ComplianceSharedAreasSwitchMethods = {
  Switch: `${COMPLIANCE_API_ROOT}/shared-areas/switch`,
  Preview: `${COMPLIANCE_API_ROOT}/shared-areas/switch/preview`,
  Runs: `${COMPLIANCE_API_ROOT}/shared-areas/switch-runs`,
};

/**
 * "Brug fælles områder i Adhoc og flydelag" (admin only; 404 while the module is off). A refusal answers 200 with
 * success false and the server's text.
 */
@Injectable({providedIn: 'root'})
export class ComplianceSharedAreasSwitchService {
  private apiBaseService = inject(ApiBaseService);

  get(): Observable<OperationDataResult<SharedAreasSwitchModel>> {
    return this.apiBaseService.get(ComplianceSharedAreasSwitchMethods.Switch);
  }

  /** Turning it on links every property's Adhoc areas and tanks in the request, so the answer may take a while. */
  set(enabled: boolean): Observable<OperationDataResult<SharedAreasSwitchModel>> {
    return this.apiBaseService.put(ComplianceSharedAreasSwitchMethods.Switch, {enabled});
  }

  preview(): Observable<OperationDataResult<SharedAreasSwitchPreviewListModel>> {
    return this.apiBaseService.get(ComplianceSharedAreasSwitchMethods.Preview);
  }

  runs(): Observable<OperationDataResult<SharedAreasSwitchRunModel[]>> {
    return this.apiBaseService.get(ComplianceSharedAreasSwitchMethods.Runs);
  }
}
