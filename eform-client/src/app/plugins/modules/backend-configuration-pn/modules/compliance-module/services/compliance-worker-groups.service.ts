import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  MiljoeteamAssignResultModel,
  MiljoeteamStatusModel,
  StandardGroupsPreviewModel,
  StandardGroupsResultModel,
  WorkerGroupListModel,
  WorkerGroupSaveModel,
} from '../models/compliance-worker-groups.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of ComplianceWorkerGroupsController.cs. */
export const ComplianceWorkerGroupsMethods = {
  Groups: `${COMPLIANCE_API_ROOT}/worker-groups`,
  StandardPreview: `${COMPLIANCE_API_ROOT}/worker-groups/standard/preview`,
  Standard: `${COMPLIANCE_API_ROOT}/worker-groups/standard`,
  MiljoeteamEnsure: `${COMPLIANCE_API_ROOT}/worker-groups/miljoeteam/ensure`,
  MiljoeteamAssign: `${COMPLIANCE_API_ROOT}/worker-groups/miljoeteam/assign`,
};

/**
 * "Grupper" and Miljøteam (R11; admin only, 404 while the module is off). A refusal answers 200 with success false and
 * a localised message.
 */
@Injectable({providedIn: 'root'})
export class ComplianceWorkerGroupsService {
  private apiBaseService = inject(ApiBaseService);

  list(): Observable<OperationDataResult<WorkerGroupListModel>> {
    return this.apiBaseService.get(ComplianceWorkerGroupsMethods.Groups);
  }

  /** "Ny gruppe". */
  create(model: WorkerGroupSaveModel): Observable<OperationDataResult<{tagId: number}>> {
    return this.apiBaseService.post(ComplianceWorkerGroupsMethods.Groups, model);
  }

  update(tagId: number, model: WorkerGroupSaveModel): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceWorkerGroupsMethods.Groups}/${tagId}`, model);
  }

  delete(tagId: number): Observable<OperationResult> {
    return this.apiBaseService.delete(`${ComplianceWorkerGroupsMethods.Groups}/${tagId}`);
  }

  /** "Tilføj". */
  addMember(tagId: number, siteId: number): Observable<OperationResult> {
    return this.apiBaseService.post(`${ComplianceWorkerGroupsMethods.Groups}/${tagId}/members/${siteId}`, {});
  }

  /** "Fjern". */
  removeMember(tagId: number, siteId: number): Observable<OperationResult> {
    return this.apiBaseService.delete(`${ComplianceWorkerGroupsMethods.Groups}/${tagId}/members/${siteId}`);
  }

  standardPreview(): Observable<OperationDataResult<StandardGroupsPreviewModel>> {
    return this.apiBaseService.get(ComplianceWorkerGroupsMethods.StandardPreview);
  }

  /** "Opret standardgrupper": the ticked names; existing ones are skipped by the server too. */
  createStandard(names: string[]): Observable<OperationDataResult<StandardGroupsResultModel>> {
    return this.apiBaseService.post(ComplianceWorkerGroupsMethods.Standard, {names});
  }

  /** Miljøteam on first use; with repair, "Opret Miljøteam igen". Answers the banner's coverage too. */
  ensureMiljoeteam(repair = false): Observable<OperationDataResult<MiljoeteamStatusModel>> {
    return this.apiBaseService.post(ComplianceWorkerGroupsMethods.MiljoeteamEnsure, {repair});
  }

  /** "Tildel Miljøteam på ‹ejendom›". */
  assignMiljoeteam(propertyId: number, siteIds: number[]): Observable<OperationDataResult<MiljoeteamAssignResultModel>> {
    return this.apiBaseService.post(ComplianceWorkerGroupsMethods.MiljoeteamAssign, {propertyId, siteIds});
  }
}
