import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  WorkerBulkGroupsModel,
  WorkerBulkLanguageModel,
  WorkerBulkPropertiesModel,
  WorkerBulkResultModel,
  WorkerImportPreviewModel,
  WorkerImportResultModel,
  WorkerListModel,
  WorkerListRequest,
  WorkerPhotoModel,
  WorkerResignModel,
  WorkerResignResultModel,
  WorkerRoleModel,
  WorkerSaveModel,
  WorkerSaveResultModel,
} from '../models/compliance-workers.models';
import {RoleChangePreviewModel} from '../models/compliance-role-rights.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of ComplianceWorkersController.cs. */
export const ComplianceWorkersMethods = {
  Workers: `${COMPLIANCE_API_ROOT}/workers`,
  WorkerRoles: `${COMPLIANCE_API_ROOT}/worker-roles`,
  /** ComplianceRoleRightsController.cs (R17b). */
  RoleChange: `${COMPLIANCE_API_ROOT}/role-rights/role-change`,
};

/**
 * The new Medarbejdere view (admin only; 404 while the module is off). A refusal answers 200 with success false and a
 * localised message, which the host's ApiBaseService shows as a toast.
 */
@Injectable({providedIn: 'root'})
export class ComplianceWorkersService {
  private apiBaseService = inject(ApiBaseService);

  /** One tab of the list, with both tabs' counts. Empty filters are left out of the query. */
  list(request: WorkerListRequest): Observable<OperationDataResult<WorkerListModel>> {
    const params: Record<string, string | number> = {tab: request.tab};
    const search = request.search?.trim();
    if (search) {
      params.search = search;
    }
    for (const key of ['roleId', 'tagId', 'propertyId'] as const) {
      const value = request[key];
      if (value != null) {
        params[key] = value;
      }
    }
    if (request.languageCode) {
      params.languageCode = request.languageCode;
    }
    return this.apiBaseService.get(ComplianceWorkersMethods.Workers, params);
  }

  roles(): Observable<OperationDataResult<WorkerRoleModel[]>> {
    return this.apiBaseService.get(ComplianceWorkersMethods.WorkerRoles);
  }

  /** R17b: what saving the role on the worker would change in its functions; empty while the switch is off. */
  roleChange(siteId: number, roleId: number | null): Observable<OperationDataResult<RoleChangePreviewModel>> {
    const params: Record<string, number> = {siteId};
    if (roleId != null) {
      params.roleId = roleId;
    }
    return this.apiBaseService.get(ComplianceWorkersMethods.RoleChange, params);
  }

  /** "Opret medarbejder". */
  create(model: WorkerSaveModel): Observable<OperationDataResult<WorkerSaveResultModel>> {
    return this.apiBaseService.post(ComplianceWorkersMethods.Workers, model);
  }

  /** "Redigér". */
  update(siteId: number, model: WorkerSaveModel): Observable<OperationDataResult<WorkerSaveResultModel>> {
    return this.apiBaseService.put(`${ComplianceWorkersMethods.Workers}/${siteId}`, model);
  }

  /** "Ophør"; R10: while a gap is unresolved it answers success false with the coverage. */
  resign(siteId: number, model: WorkerResignModel): Observable<OperationDataResult<WorkerResignResultModel>> {
    return this.apiBaseService.post(`${ComplianceWorkersMethods.Workers}/${siteId}/resign`, model);
  }

  /** R13 "Tildel ejendom"; while a gap is unresolved it answers success false with the coverage. */
  bulkProperties(model: WorkerBulkPropertiesModel): Observable<OperationDataResult<WorkerBulkResultModel>> {
    return this.apiBaseService.post(`${ComplianceWorkersMethods.Workers}/bulk/properties`, model);
  }

  /** R13 "Tildel gruppe"; while a gap is unresolved it answers success false with the coverage. */
  bulkGroups(model: WorkerBulkGroupsModel): Observable<OperationDataResult<WorkerBulkResultModel>> {
    return this.apiBaseService.post(`${ComplianceWorkersMethods.Workers}/bulk/groups`, model);
  }

  /** R13 "Tildel sprog". */
  bulkLanguage(model: WorkerBulkLanguageModel): Observable<OperationDataResult<WorkerBulkResultModel>> {
    return this.apiBaseService.post(`${ComplianceWorkersMethods.Workers}/bulk/language`, model);
  }

  /** "Vælg fil" (N7): a JPEG, already cropped and scaled by the dialog. */
  uploadPhoto(siteId: number, file: File): Observable<OperationDataResult<WorkerPhotoModel>> {
    return this.apiBaseService.postFormData(this.photoUrl(siteId), {file});
  }

  /** "Fjern billede" (N7). */
  removePhoto(siteId: number): Observable<OperationResult> {
    return this.apiBaseService.delete(this.photoUrl(siteId));
  }

  /** The photo's bytes, read with the admin's token (there is no public address, X3). */
  photo(siteId: number): Observable<Blob> {
    return this.apiBaseService.getBlobData(this.photoUrl(siteId));
  }

  /** N6 "Tjek rækker": every row of the file with its status. Writes nothing. */
  importDryRun(file: File): Observable<OperationDataResult<WorkerImportPreviewModel>> {
    return this.apiBaseService.postFormData(`${ComplianceWorkersMethods.Workers}/import/dry-run`, {file});
  }

  /** N6 "Importér ‹n› medarbejdere": the same file again; every row still Klar is created through Opret. */
  importCommit(file: File): Observable<OperationDataResult<WorkerImportResultModel>> {
    return this.apiBaseService.postFormData(`${ComplianceWorkersMethods.Workers}/import/commit`, {file});
  }

  /** N6 "Hent skabelon (XLSX / CSV)". */
  importTemplate(format: 'xlsx' | 'csv'): Observable<Blob> {
    return this.apiBaseService.getBlobData(`${ComplianceWorkersMethods.Workers}/import/template`, {format});
  }

  /** "Genansæt". */
  rehire(siteId: number): Observable<OperationResult> {
    return this.apiBaseService.post(`${ComplianceWorkersMethods.Workers}/${siteId}/rehire`, {});
  }

  private photoUrl(siteId: number): string {
    return `${ComplianceWorkersMethods.Workers}/${siteId}/photo`;
  }
}
