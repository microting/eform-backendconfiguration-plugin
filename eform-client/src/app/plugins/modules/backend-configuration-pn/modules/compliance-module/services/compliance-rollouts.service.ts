import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  ControlPreviewRowModel,
  ControlPropertyRunResultModel,
  ControlRolloutListItemModel,
  ControlRolloutModel,
  ControlRolloutPlanModel,
  ControlRolloutPlanRequestModel,
  ControlRolloutRunModel,
} from '../models/compliance-rollouts.models';

const ROOT = 'api/backend-configuration-pn/compliance-module';

/** Routes of ComplianceRolloutsController.cs. */
export const ComplianceRolloutsMethods = {
  Rollouts: `${ROOT}/rollouts`,
  GroupCheck: `${ROOT}/rollouts/group-check`,
  Plan: `${ROOT}/rollouts/plan`,
};

/**
 * Rollouts of a control set to properties, their preview and their runs (admin only; 404 while the module is off).
 * Provided by the module's routes (compliance-module.routing.ts), not in root.
 */
@Injectable()
export class ComplianceRolloutsService {
  private apiBaseService = inject(ApiBaseService);

  getRollouts(): Observable<OperationDataResult<ControlRolloutListItemModel[]>> {
    return this.apiBaseService.get(ComplianceRolloutsMethods.Rollouts);
  }

  getRollout(id: number): Observable<OperationDataResult<ControlRolloutModel>> {
    return this.apiBaseService.get(`${ComplianceRolloutsMethods.Rollouts}/${id}`);
  }

  createRollout(model: ControlRolloutModel): Observable<OperationDataResult<number>> {
    return this.apiBaseService.post(ComplianceRolloutsMethods.Rollouts, model);
  }

  updateRollout(model: ControlRolloutModel): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceRolloutsMethods.Rollouts}/${model.id}`, model);
  }

  /**
   * The ids of the properties where the group has no live member. The list goes as repeated keys, which is how
   * ASP.NET binds List&lt;int&gt;; ApiBaseService's params would send "1,2".
   */
  checkGroup(workerTagId: number, propertyIds: number[]): Observable<OperationDataResult<number[]>> {
    const query = [`workerTagId=${workerTagId}`, ...propertyIds.map(id => `propertyIds=${id}`)].join('&');
    return this.apiBaseService.get(`${ComplianceRolloutsMethods.GroupCheck}?${query}`);
  }

  /** Step 2 of a run ("Planlæg"): the set's tasks and the groups on the chosen properties. Writes nothing. */
  plan(model: ControlRolloutPlanRequestModel): Observable<OperationDataResult<ControlRolloutPlanModel>> {
    return this.apiBaseService.post(ComplianceRolloutsMethods.Plan, model);
  }

  /** Writes nothing. */
  preview(id: number): Observable<OperationDataResult<ControlPreviewRowModel[]>> {
    return this.apiBaseService.post(`${ComplianceRolloutsMethods.Rollouts}/${id}/preview`, {});
  }

  startRun(id: number): Observable<OperationDataResult<ControlRolloutRunModel>> {
    return this.apiBaseService.post(`${ComplianceRolloutsMethods.Rollouts}/${id}/runs`, {});
  }

  /**
   * Runs one property; idempotent. No toast: the progress shows the outcome of each property itself. A refusal
   * (group without members, property busy) answers success false with the result; a 404 means the module is off.
   */
  runProperty(id: number, runId: number, propertyId: number):
    Observable<OperationDataResult<ControlPropertyRunResultModel>> {
    return this.apiBaseService.postNoToast(
      `${ComplianceRolloutsMethods.Rollouts}/${id}/runs/${runId}/properties/${propertyId}`, {});
  }
}
