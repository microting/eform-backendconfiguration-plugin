import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  ComplianceFolderCreateModel,
  ComplianceFolderModel,
  CompliancePreviewFieldModel,
  ComplianceSopModel,
  ComplianceTemplateCopyModel,
  ComplianceTemplateCreateModel,
  ComplianceTemplateListItemModel,
  ComplianceTemplateListRequest,
  ComplianceTemplateModel,
  ComplianceTemplateMoveModel,
  ComplianceTemplateUsageModel,
} from '../models/compliance-templates.models';

/** The API root of every compliance-module controller. */
export const COMPLIANCE_API_ROOT = 'api/backend-configuration-pn/compliance-module';

/** Routes of ComplianceFoldersController.cs and ComplianceTemplatesController.cs. */
export const ComplianceTemplatesMethods = {
  Folders: `${COMPLIANCE_API_ROOT}/folders`,
  Templates: `${COMPLIANCE_API_ROOT}/templates`,
};

/**
 * The compliance templates' folders, list, editor and preview (admin only; 404 while the module is off).
 * A refusal answers HTTP 400, 404 or 409 with a Danish message; callers show it with complianceErrorMessage.
 */
@Injectable({providedIn: 'root'})
export class ComplianceTemplatesService {
  private apiBaseService = inject(ApiBaseService);

  getFolders(): Observable<OperationDataResult<ComplianceFolderModel[]>> {
    return this.apiBaseService.get(ComplianceTemplatesMethods.Folders);
  }

  createFolder(model: ComplianceFolderCreateModel): Observable<OperationDataResult<number>> {
    return this.apiBaseService.post(ComplianceTemplatesMethods.Folders, model);
  }

  /** Deletes the folder and every folder below it; the server refuses when a live template or a locked folder is in it. */
  deleteFolderTree(id: number): Observable<OperationResult> {
    return this.apiBaseService.delete(`${ComplianceTemplatesMethods.Folders}/${id}/tree`);
  }

  getTemplates(request: ComplianceTemplateListRequest): Observable<OperationDataResult<ComplianceTemplateListItemModel[]>> {
    return this.apiBaseService.get(ComplianceTemplatesMethods.Templates, request);
  }

  getTemplate(id: number): Observable<OperationDataResult<ComplianceTemplateModel>> {
    return this.apiBaseService.get(`${ComplianceTemplatesMethods.Templates}/${id}`);
  }

  createTemplate(model: ComplianceTemplateCreateModel): Observable<OperationDataResult<number>> {
    return this.apiBaseService.post(ComplianceTemplatesMethods.Templates, model);
  }

  updateTemplate(model: ComplianceTemplateModel): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceTemplatesMethods.Templates}/${model.id}`, model);
  }

  copyTemplate(id: number, model: ComplianceTemplateCopyModel): Observable<OperationDataResult<number>> {
    return this.apiBaseService.post(`${ComplianceTemplatesMethods.Templates}/${id}/copy`, model);
  }

  deleteTemplate(id: number): Observable<OperationResult> {
    return this.apiBaseService.delete(`${ComplianceTemplatesMethods.Templates}/${id}`);
  }

  /** "Flyt til mappe" for many templates at once; all or nothing. */
  moveTemplates(model: ComplianceTemplateMoveModel): Observable<OperationResult> {
    return this.apiBaseService.post(`${ComplianceTemplatesMethods.Templates}/move`, model);
  }

  /** "Bruges på N ejendomme": the properties the template is used on. */
  getUsage(id: number): Observable<OperationDataResult<ComplianceTemplateUsageModel[]>> {
    return this.apiBaseService.get(`${ComplianceTemplatesMethods.Templates}/${id}/usage`);
  }

  getPreview(id: number, languageId: number): Observable<OperationDataResult<CompliancePreviewFieldModel[]>> {
    return this.apiBaseService.get(`${ComplianceTemplatesMethods.Templates}/${id}/preview`, {languageId});
  }

  /** Attaches a PDF (SOP) to a saved ShowPdf field, replacing the one it has (ComplianceTemplateSopController). */
  uploadSop(templateId: number, fieldId: number, file: File): Observable<OperationDataResult<ComplianceSopModel>> {
    return this.apiBaseService.postFormData(this.sopUrl(templateId, fieldId), {file});
  }

  /** The field's PDF, read with the bearer token (a plain link would answer 401). */
  downloadSop(templateId: number, fieldId: number): Observable<Blob> {
    return this.apiBaseService.getBlobData(this.sopUrl(templateId, fieldId));
  }

  deleteSop(templateId: number, fieldId: number): Observable<OperationResult> {
    return this.apiBaseService.delete(this.sopUrl(templateId, fieldId));
  }

  private sopUrl(templateId: number, fieldId: number): string {
    return `${ComplianceTemplatesMethods.Templates}/${templateId}/fields/${fieldId}/sop`;
  }
}

/** The key shown when a refusal carries no readable message (the host's interceptor swallows a 400's body). */
export const COMPLIANCE_GENERIC_ERROR = 'Compliance module: The change was not saved';

/**
 * The server's Danish reason for a refused call: the body of a 404/409 HttpErrorResponse, or of a 200 answer with
 * success false. Undefined when there is none (the host's interceptor rethrows a 400 as an empty string).
 */
export function complianceErrorMessage(error: unknown): string | undefined {
  const body = (error as {error?: {message?: unknown}} | null)?.error ?? error;
  const message = (body as {message?: unknown} | null)?.message;
  return typeof message === 'string' && message ? message : undefined;
}
