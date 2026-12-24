import {HttpClient, HttpContext} from '@angular/common/http';
import {Injectable} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {BACKGROUND_CHECK, SKIP_LOADER} from 'src/app/common/interceptors';
import {
  AdhocAreaCreateModel,
  AdhocMeModel,
  AdhocAreaModel,
  AdhocAreaRenameModel,
  AdhocCommentCreateModel,
  AdhocCopyTaskModel,
  AdhocDispatchModel,
  AdhocDispatchResultModel,
  AdhocGroupModel,
  AdhocKpiQuery,
  AdhocKpisModel,
  AdhocPropertyModel,
  AdhocRuleModel,
  AdhocRuleUpdateModel,
  AdhocSetCompletedModel,
  AdhocTagCreateModel,
  AdhocTagModel,
  AdhocTaskCreateModel,
  AdhocTaskFiltersModel,
  AdhocTaskIndexResultModel,
  AdhocTaskModel,
  AdhocTaskPhotoModel,
  AdhocWorkerModel,
} from '../models';

/**
 * REST façade for the "Adhoc overblik" dashboard (M5/F3). Routes mirror the
 * merged AdhocController.cs (M3-B6, extended M5-P2/P3) exactly - see
 * flutter-adhoc/.superpowers/sdd/m5-p1-p3-report.md for the contract this
 * was verified against.
 */
export let BackendConfigurationPnAdhocMethods = {
  Index: 'api/backend-configuration-pn/adhoc/index',
  Me: 'api/backend-configuration-pn/adhoc/me',
  Tasks: 'api/backend-configuration-pn/adhoc/',
  Properties: 'api/backend-configuration-pn/adhoc/properties',
  Areas: 'api/backend-configuration-pn/adhoc/areas',
  Workers: 'api/backend-configuration-pn/adhoc/workers',
  Groups: 'api/backend-configuration-pn/adhoc/groups',
  Tags: 'api/backend-configuration-pn/adhoc/tags',
  Photos: 'api/backend-configuration-pn/adhoc/photos',
  Rules: 'api/backend-configuration-pn/adhoc/rules',
  Kpis: 'api/backend-configuration-pn/adhoc/kpis',
};

/** A background reload: no page loader, no toast, and no logout, token refresh or retry on failure (BACKGROUND_CHECK). */
const quietContext = () => new HttpContext().set(SKIP_LOADER, true).set(BACKGROUND_CHECK, true);

/** The KPI query string: from/to, and propertyId only when set. */
const kpiParams = (q: AdhocKpiQuery): Record<string, string | number> =>
  q.propertyId != null ? {from: q.from, to: q.to, propertyId: q.propertyId} : {from: q.from, to: q.to};

@Injectable({
  providedIn: 'root',
})
export class BackendConfigurationPnAdhocService {
  constructor(private apiBaseService: ApiBaseService, private http: HttpClient) {
  }

  // -----------------------------------------------------------------
  // Tasks
  // -----------------------------------------------------------------

  /** Who the caller is to Adhoc: kind, name, role and reachable properties. */
  getMe(): Observable<OperationDataResult<AdhocMeModel>> {
    return this.apiBaseService.get(BackendConfigurationPnAdhocMethods.Me);
  }

  /**
   * The KPI tiles (spec §16). No toast: the tiles show their own error line (U9). SKIP_LOADER makes the host's
   * HttpErrorInterceptor rethrow a failed read instead of retrying it and ending it silently (no value, no error),
   * so the tiles always leave their loading state; a 403 still goes through its token-refresh path first.
   */
  getKpis(q: AdhocKpiQuery): Observable<OperationDataResult<AdhocKpisModel>> {
    return this.apiBaseService.getNoToast(BackendConfigurationPnAdhocMethods.Kpis, kpiParams(q),
      new HttpContext().set(SKIP_LOADER, true));
  }

  /** Background reload of the KPI tiles (a live reload): no loader, no toast, and never a logout or token refresh. */
  getKpisQuiet(q: AdhocKpiQuery): Observable<OperationDataResult<AdhocKpisModel>> {
    return this.apiBaseService.getNoToast(BackendConfigurationPnAdhocMethods.Kpis, kpiParams(q), quietContext());
  }

  getTasks(model: AdhocTaskFiltersModel): Observable<OperationDataResult<AdhocTaskIndexResultModel>> {
    return this.apiBaseService.post(BackendConfigurationPnAdhocMethods.Index, model);
  }

  getTask(id: number): Observable<OperationDataResult<AdhocTaskModel>> {
    return this.apiBaseService.get(`${BackendConfigurationPnAdhocMethods.Tasks}${id}`);
  }

  /**
   * Background reload: no page loader (SKIP_LOADER) and no toast. HttpClient is used directly because
   * ApiBaseService.postNoToast takes no HttpContext; the host's JwtInterceptor adds the token.
   */
  getTasksQuiet(model: AdhocTaskFiltersModel): Observable<OperationDataResult<AdhocTaskIndexResultModel>> {
    return this.http.post<OperationDataResult<AdhocTaskIndexResultModel>>(
      BackendConfigurationPnAdhocMethods.Index, model, {context: quietContext()});
  }

  /** Background reload of one task: no page loader and no toast. */
  getTaskQuiet(id: number): Observable<OperationDataResult<AdhocTaskModel>> {
    return this.apiBaseService.getNoToast(`${BackendConfigurationPnAdhocMethods.Tasks}${id}`, undefined,
      quietContext());
  }

  createTask(model: AdhocTaskCreateModel): Observable<OperationDataResult<AdhocTaskModel>> {
    return this.apiBaseService.post(BackendConfigurationPnAdhocMethods.Tasks, model);
  }

  /** No toast: the panel shows one message for a refusal (edit_conflict or another error). */
  updateTask(id: number, model: AdhocTaskCreateModel): Observable<OperationDataResult<AdhocTaskModel>> {
    return this.apiBaseService.putNoToast(`${BackendConfigurationPnAdhocMethods.Tasks}${id}`, model);
  }

  setCompleted(
    id: number,
    completed: boolean,
    completedByWorkerId?: number | null
  ): Observable<OperationDataResult<AdhocTaskModel>> {
    const body: AdhocSetCompletedModel = {completed, completedByWorkerId};
    return this.apiBaseService.post(`${BackendConfigurationPnAdhocMethods.Tasks}${id}/completed`, body);
  }

  archiveTask(id: number): Observable<OperationDataResult<AdhocTaskModel>> {
    return this.apiBaseService.post(`${BackendConfigurationPnAdhocMethods.Tasks}${id}/archive`, {});
  }

  reopenTask(id: number): Observable<OperationDataResult<AdhocTaskModel>> {
    return this.apiBaseService.post(`${BackendConfigurationPnAdhocMethods.Tasks}${id}/reopen`, {});
  }

  /** Udsend (spec §13.1). No toast: the panel shows one message for a refusal (edit_conflict or another error). */
  dispatchTask(id: number, model: AdhocDispatchModel): Observable<OperationDataResult<AdhocDispatchResultModel>> {
    return this.apiBaseService.postNoToast(`${BackendConfigurationPnAdhocMethods.Tasks}${id}/dispatch`, model);
  }

  /** Gendan: an archived task goes back to Udførte (or Åbne when it was never completed). */
  restoreTask(id: number): Observable<OperationDataResult<AdhocTaskModel>> {
    return this.apiBaseService.post(`${BackendConfigurationPnAdhocMethods.Tasks}${id}/restore`, {});
  }

  deleteTask(id: number): Observable<OperationResult> {
    return this.apiBaseService.delete(`${BackendConfigurationPnAdhocMethods.Tasks}${id}`);
  }

  copyTask(id: number, includeComments: boolean): Observable<OperationDataResult<AdhocTaskModel>> {
    const body: AdhocCopyTaskModel = {includeComments};
    return this.apiBaseService.post(`${BackendConfigurationPnAdhocMethods.Tasks}${id}/copy`, body);
  }

  addComment(id: number, text: string): Observable<OperationDataResult<AdhocTaskModel>> {
    const body: AdhocCommentCreateModel = {text};
    return this.apiBaseService.post(`${BackendConfigurationPnAdhocMethods.Tasks}${id}/comments`, body);
  }

  // -----------------------------------------------------------------
  // Rules (Regler)
  // -----------------------------------------------------------------

  getRules(): Observable<OperationDataResult<AdhocRuleModel>> {
    return this.apiBaseService.get(BackendConfigurationPnAdhocMethods.Rules);
  }

  /** A refusal (not a leader) is `success: false` with a message; ApiBaseService shows the toast. */
  updateSubmitOnlyRule(model: AdhocRuleUpdateModel): Observable<OperationDataResult<AdhocRuleModel>> {
    return this.apiBaseService.put(`${BackendConfigurationPnAdhocMethods.Rules}/submit_only`, model);
  }

  // -----------------------------------------------------------------
  // Reference data
  // -----------------------------------------------------------------

  getProperties(): Observable<OperationDataResult<AdhocPropertyModel[]>> {
    return this.apiBaseService.get(BackendConfigurationPnAdhocMethods.Properties);
  }

  getAreas(propertyId: number): Observable<OperationDataResult<AdhocAreaModel[]>> {
    return this.apiBaseService.get(BackendConfigurationPnAdhocMethods.Areas, {propertyId});
  }

  createAreas(propertyId: number, names: string[]): Observable<OperationDataResult<AdhocAreaModel[]>> {
    const body: AdhocAreaCreateModel = {propertyId, names};
    return this.apiBaseService.post(BackendConfigurationPnAdhocMethods.Areas, body);
  }

  renameArea(id: number, name: string): Observable<OperationDataResult<AdhocAreaModel>> {
    const body: AdhocAreaRenameModel = {name};
    return this.apiBaseService.put(`${BackendConfigurationPnAdhocMethods.Areas}/${id}`, body);
  }

  deleteArea(id: number): Observable<OperationResult> {
    return this.apiBaseService.delete(`${BackendConfigurationPnAdhocMethods.Areas}/${id}`);
  }

  /** Without a property: the workers of every property the caller can see (the list's "Tildelt" filter). */
  getWorkers(propertyId?: number | null): Observable<OperationDataResult<AdhocWorkerModel[]>> {
    return propertyId == null
      ? this.apiBaseService.get(BackendConfigurationPnAdhocMethods.Workers)
      : this.apiBaseService.get(BackendConfigurationPnAdhocMethods.Workers, {propertyId});
  }

  /** Worker groups with members on the property (Tildelt picker, Historik names). */
  getGroups(propertyId: number): Observable<OperationDataResult<AdhocGroupModel[]>> {
    return this.apiBaseService.get(BackendConfigurationPnAdhocMethods.Groups, {propertyId});
  }

  // -----------------------------------------------------------------
  // Tags
  // -----------------------------------------------------------------

  getTags(): Observable<OperationDataResult<AdhocTagModel[]>> {
    return this.apiBaseService.get(BackendConfigurationPnAdhocMethods.Tags);
  }

  createTag(name: string): Observable<OperationDataResult<AdhocTagModel>> {
    const body: AdhocTagCreateModel = {name};
    return this.apiBaseService.post(BackendConfigurationPnAdhocMethods.Tags, body);
  }

  renameTag(id: number, name: string): Observable<OperationDataResult<AdhocTagModel>> {
    const body: AdhocTagCreateModel = {name};
    return this.apiBaseService.put(`${BackendConfigurationPnAdhocMethods.Tags}/${id}`, body);
  }

  deleteTag(id: number): Observable<OperationResult> {
    return this.apiBaseService.delete(`${BackendConfigurationPnAdhocMethods.Tags}/${id}`);
  }

  // -----------------------------------------------------------------
  // Photos
  // -----------------------------------------------------------------

  uploadPhoto(taskId: number, file: File): Observable<OperationDataResult<AdhocTaskPhotoModel>> {
    return this.apiBaseService.postFormData(
      `${BackendConfigurationPnAdhocMethods.Tasks}${taskId}/photos`,
      {file}
    );
  }

  /**
   * Pure URL builder for `<img src>` thumbnails (via the repo's authImage
   * pipe) - mirrors `BackendConfigurationPnCalendarFilesService.downloadUrl`.
   * For an authenticated Blob fetch use {@link getPhotoBlob} instead.
   */
  photoUrl(photoId: number): string {
    return `/${BackendConfigurationPnAdhocMethods.Photos}/${photoId}`;
  }

  getPhotoBlob(photoId: number): Observable<Blob> {
    return this.apiBaseService.getBlobData(`${BackendConfigurationPnAdhocMethods.Photos}/${photoId}`);
  }

  /** Removes one photo explicitly (spec §10.3); answers with the task. */
  removePhoto(taskId: number, photoId: number): Observable<OperationDataResult<AdhocTaskModel>> {
    return this.apiBaseService.delete(`${BackendConfigurationPnAdhocMethods.Tasks}${taskId}/photos/${photoId}`);
  }
}
