import {HttpContext} from '@angular/common/http';
import {Injectable} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {BACKGROUND_CHECK, SKIP_LOADER} from 'src/app/common/interceptors';
import {
  AdhocFolderCreateModel,
  AdhocFolderDeleteResult,
  AdhocFolderModel,
  AdhocFolderMoveModel,
  AdhocFolderSummaryModel,
  AdhocTasksMoveModel,
  AdhocTasksMoveResult,
} from '../models';

/** Routes of AdhocFoldersController.cs (Adhoc M6, spec §17.1). */
export const BackendConfigurationPnAdhocFoldersMethods = {
  Folders: 'api/backend-configuration-pn/adhoc/folders',
  FolderSummary: 'api/backend-configuration-pn/adhoc/folders/summary',
  MoveTasks: 'api/backend-configuration-pn/adhoc/tasks/move',
};

/** Customer-wide Adhoc folders: tree, create, rename, move, delete (tasks to "Uden mappe") and bulk task move. */
/** A background reload: no page loader, no toast, and no logout, token refresh or retry on failure (BACKGROUND_CHECK). */
const quietContext = () => new HttpContext().set(SKIP_LOADER, true).set(BACKGROUND_CHECK, true);

@Injectable({
  providedIn: 'root',
})
export class BackendConfigurationPnAdhocFoldersService {
  constructor(private apiBaseService: ApiBaseService) {
  }

  getFolders(): Observable<OperationDataResult<AdhocFolderModel[]>> {
    return this.apiBaseService.get(BackendConfigurationPnAdhocFoldersMethods.Folders);
  }

  /** Open counts for the tree's fixed rows "Alle opgaver" and "Uden mappe". */
  getFolderSummary(): Observable<OperationDataResult<AdhocFolderSummaryModel>> {
    return this.apiBaseService.get(BackendConfigurationPnAdhocFoldersMethods.FolderSummary);
  }

  /** Background reload: no page loader and no toast. */
  getFoldersQuiet(): Observable<OperationDataResult<AdhocFolderModel[]>> {
    return this.apiBaseService.getNoToast(BackendConfigurationPnAdhocFoldersMethods.Folders, undefined,
      quietContext());
  }

  /** Background reload: no page loader and no toast. */
  getFolderSummaryQuiet(): Observable<OperationDataResult<AdhocFolderSummaryModel>> {
    return this.apiBaseService.getNoToast(BackendConfigurationPnAdhocFoldersMethods.FolderSummary, undefined,
      quietContext());
  }

  createFolder(model: AdhocFolderCreateModel): Observable<OperationDataResult<AdhocFolderModel>> {
    return this.apiBaseService.post(BackendConfigurationPnAdhocFoldersMethods.Folders, model);
  }

  renameFolder(id: number, name: string): Observable<OperationDataResult<AdhocFolderModel>> {
    return this.apiBaseService.put(`${BackendConfigurationPnAdhocFoldersMethods.Folders}/${id}`, {name});
  }

  /** dryRun = true only counts the folders and tasks the delete would affect (for the confirm text). */
  deleteFolder(id: number, dryRun = false): Observable<OperationDataResult<AdhocFolderDeleteResult>> {
    return this.apiBaseService.delete(`${BackendConfigurationPnAdhocFoldersMethods.Folders}/${id}`, {dryRun});
  }

  moveFolder(id: number, model: AdhocFolderMoveModel): Observable<OperationResult> {
    return this.apiBaseService.post(`${BackendConfigurationPnAdhocFoldersMethods.Folders}/${id}/move`, model);
  }

  moveTasks(model: AdhocTasksMoveModel): Observable<OperationDataResult<AdhocTasksMoveResult>> {
    return this.apiBaseService.post(BackendConfigurationPnAdhocFoldersMethods.MoveTasks, model);
  }
}
