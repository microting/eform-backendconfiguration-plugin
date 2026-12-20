import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  ComplianceTemplateDraftStateModel,
  ControlSetCreateModel,
  ControlSetListItemModel,
  ControlSetModel,
  ControlSetTemplateModel,
} from '../models/compliance-control-sets.models';
import {ComplianceTemplateModel} from '../models/compliance-templates.models';

const ROOT = 'api/backend-configuration-pn/compliance-module';

/**
 * Routes of ComplianceControlSetsController.cs, ComplianceTemplateDraftsController.cs and
 * ComplianceTemplateDraftDiscardController.cs.
 */
export const ComplianceControlSetsMethods = {
  Sets: `${ROOT}/sets`,
  Templates: `${ROOT}/templates`,
};

/**
 * Control sets ("Program") and the draft and publish of a template in use (admin only; 404 while the module is off).
 * A locked set answers 409. Provided by the module's routes (compliance-module.routing.ts), not in root.
 */
@Injectable()
export class ComplianceControlSetsService {
  private apiBaseService = inject(ApiBaseService);

  getSets(): Observable<OperationDataResult<ControlSetListItemModel[]>> {
    return this.apiBaseService.get(ComplianceControlSetsMethods.Sets);
  }

  getSet(id: number): Observable<OperationDataResult<ControlSetModel>> {
    return this.apiBaseService.get(`${ComplianceControlSetsMethods.Sets}/${id}`);
  }

  createSet(model: ControlSetCreateModel): Observable<OperationDataResult<number>> {
    return this.apiBaseService.post(ComplianceControlSetsMethods.Sets, model);
  }

  updateSet(id: number, model: ControlSetCreateModel): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceControlSetsMethods.Sets}/${id}`, model);
  }

  deleteSet(id: number): Observable<OperationResult> {
    return this.apiBaseService.delete(`${ComplianceControlSetsMethods.Sets}/${id}`);
  }

  copySet(id: number): Observable<OperationDataResult<number>> {
    return this.apiBaseService.post(`${ComplianceControlSetsMethods.Sets}/${id}/copy`, {});
  }

  /** The whole list, in order: the server keeps, revives and removes rows to match it. */
  replaceTemplates(id: number, templates: ControlSetTemplateModel[]): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceControlSetsMethods.Sets}/${id}/templates`, templates);
  }

  /** The template's draft (null when it has none) and whether live controls use the template. */
  getDraft(templateId: number): Observable<OperationDataResult<ComplianceTemplateDraftStateModel>> {
    return this.apiBaseService.get(`${ComplianceControlSetsMethods.Templates}/${templateId}/draft`);
  }

  /** "Kassér kladden": removes the draft without publishing it; no draft is a success. */
  deleteDraft(templateId: number): Observable<OperationResult> {
    return this.apiBaseService.delete(`${ComplianceControlSetsMethods.Templates}/${templateId}/draft`);
  }

  saveDraft(model: ComplianceTemplateModel): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceControlSetsMethods.Templates}/${model.id}/draft`, model);
  }

  /** Runs the template's save with the draft; the draft is gone when it succeeds, kept when it is refused. */
  publish(templateId: number): Observable<OperationResult> {
    return this.apiBaseService.post(`${ComplianceControlSetsMethods.Templates}/${templateId}/publish`, {});
  }
}
