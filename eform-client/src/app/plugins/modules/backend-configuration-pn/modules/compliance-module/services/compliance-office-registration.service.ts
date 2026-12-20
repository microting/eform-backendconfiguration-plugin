import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  OfficeRegistrationFormModel,
  OfficeRegistrationModel,
  OfficeRegistrationResultModel,
} from '../models/compliance-office-registration.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** The route of ComplianceOfficeRegistrationController.cs for one round. */
export function officeRegistrationUrl(complianceId: number): string {
  return `${COMPLIANCE_API_ROOT}/control-status/rounds/${complianceId}/office-registration`;
}

/**
 * The body of "Opret opfølgninger igen", ignored by a round the office registered. Without a worker (site 0) a round
 * the office has not registered is refused, never registered by it.
 */
export const OFFICE_FOLLOW_UP_RETRY_BODY: Readonly<OfficeRegistrationModel> = Object.freeze({
  siteId: 0, doneDate: '2000-01-01', note: null, answers: [],
});

/**
 * "Udfør fra kontoret" (admin only; 404 while the module is off). A refusal answers 400, 404 or 409 with a Danish
 * message; 409 "ComplianceOfficeBusy" means another registration of the round is running (try again).
 */
@Injectable({providedIn: 'root'})
export class ComplianceOfficeRegistrationService {
  private apiBaseService = inject(ApiBaseService);

  /** The round's property, control, planned date, workers and fields. */
  get(complianceId: number): Observable<OperationDataResult<OfficeRegistrationFormModel>> {
    return this.apiBaseService.get(officeRegistrationUrl(complianceId));
  }

  /** Registers the round for the chosen worker; the dialog shows the answer itself, so no toast. */
  register(complianceId: number, model: OfficeRegistrationModel)
    : Observable<OperationDataResult<OfficeRegistrationResultModel>> {
    return this.apiBaseService.postNoToast(officeRegistrationUrl(complianceId), model);
  }

  /** "Opret opfølgninger igen": the registration's repeat (IComplianceOfficeRegistrationService.RegisterAsync); no toast. */
  retryFollowUps(complianceId: number): Observable<OperationDataResult<OfficeRegistrationResultModel>> {
    return this.apiBaseService.postNoToast(officeRegistrationUrl(complianceId), OFFICE_FOLLOW_UP_RETRY_BODY);
  }
}
