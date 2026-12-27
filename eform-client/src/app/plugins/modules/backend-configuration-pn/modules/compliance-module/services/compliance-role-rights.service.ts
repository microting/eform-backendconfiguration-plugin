import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {RoleRightsPreviewModel} from '../models/compliance-role-rights.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of ComplianceRoleRightsController.cs. */
export const ComplianceRoleRightsMethods = {
  Preview: `${COMPLIANCE_API_ROOT}/role-rights/preview`,
  RoleRights: `${COMPLIANCE_API_ROOT}/role-rights`,
};

/** The Rolle-rettigheder switch (R17a): admin only; 404 while the module is off. Provided by its toggle. */
@Injectable()
export class ComplianceRoleRightsService {
  private apiBaseService = inject(ApiBaseService);

  preview(): Observable<OperationDataResult<RoleRightsPreviewModel>> {
    return this.apiBaseService.get(ComplianceRoleRightsMethods.Preview);
  }

  set(enabled: boolean): Observable<OperationResult> {
    return this.apiBaseService.put(ComplianceRoleRightsMethods.RoleRights, {enabled});
  }
}
