import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {MiljoetilsynVersionModel} from '../models/compliance-miljoetilsyn-version.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of ComplianceMiljoetilsynVersionController.cs. */
export const ComplianceMiljoetilsynVersionMethods = {
  Version: `${COMPLIANCE_API_ROOT}/miljoetilsyn/version`,
  Dismiss: `${COMPLIANCE_API_ROOT}/miljoetilsyn/version/dismiss`,
};

/** The Miljøtilsyn version banner (E5; admin only; 404 while the module is off). */
@Injectable()
export class ComplianceMiljoetilsynVersionService {
  private apiBaseService = inject(ApiBaseService);

  getVersion(): Observable<OperationDataResult<MiljoetilsynVersionModel>> {
    return this.apiBaseService.get(ComplianceMiljoetilsynVersionMethods.Version);
  }

  dismiss(): Observable<OperationResult> {
    return this.apiBaseService.post(ComplianceMiljoetilsynVersionMethods.Dismiss, {});
  }
}
