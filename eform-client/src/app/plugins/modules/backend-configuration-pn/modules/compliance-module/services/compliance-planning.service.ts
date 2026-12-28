import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  CompliancePlanningModel,
  ControlActionResultModel,
  ControlPlanningActionModel,
  PlanningSetupModel,
  PlanningStartPlannedResultModel,
} from '../models/compliance-planning.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';
import {ComplianceRolloutsMethods} from './compliance-rollouts.service';

/** Routes of CompliancePlanningController.cs and ComplianceOwnPointsController.cs. */
export const CompliancePlanningMethods = {
  Planning: `${COMPLIANCE_API_ROOT}/planning`,
  Actions: `${COMPLIANCE_API_ROOT}/planning/actions`,
  Controls: `${COMPLIANCE_API_ROOT}/controls`,
  Setups: `${COMPLIANCE_API_ROOT}/planning/setups`,
  StartPlanned: `${COMPLIANCE_API_ROOT}/planning/setups/start`,
};

/**
 * The "Planlægning" tab: a property's controls with their effective state, the actions on them, and a control's own
 * points (admin only; 404 while the module is off).
 */
@Injectable({providedIn: 'root'})
export class CompliancePlanningService {
  private apiBaseService = inject(ApiBaseService);

  /** With a setup (E2): only the controls that setup made on the property. */
  getPlanning(propertyId: number, rolloutId?: number): Observable<OperationDataResult<CompliancePlanningModel>> {
    return this.apiBaseService.get(CompliancePlanningMethods.Planning,
      rolloutId ? {propertyId, rolloutId} : {propertyId});
  }

  /** The saved setups, Miljøtilsyn first (E2). */
  getSetups(): Observable<OperationDataResult<PlanningSetupModel[]>> {
    return this.apiBaseService.get(CompliancePlanningMethods.Setups);
  }

  /** "Start planlagte": every not started control of the setups that has a group, on its planned date. */
  startPlanned(rolloutIds: number[]): Observable<OperationDataResult<PlanningStartPlannedResultModel>> {
    return this.apiBaseService.post(CompliancePlanningMethods.StartPlanned, {rolloutIds});
  }

  /**
   * Deletes the setup (the same action as "Nulstil kørsel" on Program): not started controls are deleted, running
   * and paused ones closed with their history kept.
   */
  resetSetup(rolloutId: number): Observable<OperationResult> {
    return this.apiBaseService.post(`${ComplianceRolloutsMethods.Rollouts}/${rolloutId}/reset`, {});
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
