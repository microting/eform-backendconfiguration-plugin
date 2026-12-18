import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  CompliancePlanningModel,
  ControlActionResultModel,
  ControlPlanningActionModel,
} from '../models/compliance-planning.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of CompliancePlanningController.cs and ComplianceOwnPointsController.cs. */
export const CompliancePlanningMethods = {
  Planning: `${COMPLIANCE_API_ROOT}/planning`,
  Actions: `${COMPLIANCE_API_ROOT}/planning/actions`,
  Controls: `${COMPLIANCE_API_ROOT}/controls`,
};

/**
 * The "Planlægning" tab: a property's controls with their effective state, the actions on them, and a control's own
 * points (admin only; 404 while the module is off).
 */
@Injectable({providedIn: 'root'})
export class CompliancePlanningService {
  private apiBaseService = inject(ApiBaseService);

  getPlanning(propertyId: number): Observable<OperationDataResult<CompliancePlanningModel>> {
    return this.apiBaseService.get(CompliancePlanningMethods.Planning, {propertyId});
  }

  /** Applied to every control one by one; each control's refusal is its own result (Danish message). */
  applyAction(model: ControlPlanningActionModel): Observable<OperationDataResult<ControlActionResultModel[]>> {
    return this.apiBaseService.post(CompliancePlanningMethods.Actions, model);
  }

  /** The id of the control's own-points template (made on the first call), to open in the template editor. */
  createOwnPoints(linkId: number): Observable<OperationDataResult<number>> {
    return this.apiBaseService.post(`${CompliancePlanningMethods.Controls}/${linkId}/own-points`, {});
  }
}
