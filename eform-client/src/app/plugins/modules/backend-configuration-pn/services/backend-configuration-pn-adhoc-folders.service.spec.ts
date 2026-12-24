import {describe, it, expect, beforeEach, vi} from 'vitest';
import {of} from 'rxjs';
import {BACKGROUND_CHECK, SKIP_LOADER} from 'src/app/common/interceptors';
import {
  BackendConfigurationPnAdhocFoldersMethods,
  BackendConfigurationPnAdhocFoldersService,
} from './backend-configuration-pn-adhoc-folders.service';

describe('BackendConfigurationPnAdhocFoldersService', () => {
  const folders = 'api/backend-configuration-pn/adhoc/folders';
  let service: BackendConfigurationPnAdhocFoldersService;
  let api: any;

  beforeEach(() => {
    api = {
      get: vi.fn().mockReturnValue(of({success: true, model: []})),
      getNoToast: vi.fn().mockReturnValue(of({success: true, model: []})),
      post: vi.fn().mockReturnValue(of({success: true, model: {}})),
      put: vi.fn().mockReturnValue(of({success: true, model: {}})),
      delete: vi.fn().mockReturnValue(of({success: true, model: {}})),
    };
    service = new BackendConfigurationPnAdhocFoldersService(api);
  });

  it('uses the controller routes', () => {
    expect(BackendConfigurationPnAdhocFoldersMethods.Folders).toBe(folders);
    expect(BackendConfigurationPnAdhocFoldersMethods.MoveTasks).toBe('api/backend-configuration-pn/adhoc/tasks/move');
  });

  it('getFoldersQuiet_reads_without_loader_or_toast', () => {
    service.getFoldersQuiet().subscribe();
    const [url, params, ctx] = api.getNoToast.mock.calls[0];
    expect(url).toBe(folders);
    expect(params).toBeUndefined();
    expect(ctx.get(SKIP_LOADER)).toBe(true);
    expect(ctx.get(BACKGROUND_CHECK)).toBe(true);
  });

  it('getFolderSummaryQuiet_reads_without_loader_or_toast', () => {
    service.getFolderSummaryQuiet().subscribe();
    const [url, params, ctx] = api.getNoToast.mock.calls[0];
    expect(url).toBe(`${folders}/summary`);
    expect(params).toBeUndefined();
    expect(ctx.get(SKIP_LOADER)).toBe(true);
    expect(ctx.get(BACKGROUND_CHECK)).toBe(true);
  });

  it('getFolders GETs folders', () => {
    service.getFolders().subscribe();

    expect(api.get).toHaveBeenCalledWith(folders);
  });

  it('getFolderSummary GETs folders/summary', () => {
    service.getFolderSummary().subscribe();

    expect(BackendConfigurationPnAdhocFoldersMethods.FolderSummary).toBe(`${folders}/summary`);
    expect(api.get).toHaveBeenCalledWith(`${folders}/summary`);
  });

  it('createFolder POSTs the name and parent to folders', () => {
    const model = {name: 'Drift', parentId: 4};

    service.createFolder(model).subscribe();

    expect(api.post).toHaveBeenCalledWith(folders, model);
  });

  it('renameFolder PUTs {name} to folders/{id}', () => {
    service.renameFolder(4, 'Stalde').subscribe();

    expect(api.put).toHaveBeenCalledWith(`${folders}/4`, {name: 'Stalde'});
  });

  it('deleteFolder DELETEs folders/{id} with dryRun=false by default', () => {
    service.deleteFolder(4).subscribe();

    expect(api.delete).toHaveBeenCalledWith(`${folders}/4`, {dryRun: false});
  });

  it('deleteFolder passes dryRun=true for the confirm counts', () => {
    service.deleteFolder(4, true).subscribe();

    expect(api.delete).toHaveBeenCalledWith(`${folders}/4`, {dryRun: true});
  });

  it('moveFolder POSTs {parentId, beforeId} to folders/{id}/move', () => {
    const model = {parentId: null, beforeId: 7};

    service.moveFolder(4, model).subscribe();

    expect(api.post).toHaveBeenCalledWith(`${folders}/4/move`, model);
  });

  it('moveTasks POSTs {taskIds, folderId} to tasks/move', () => {
    const model = {taskIds: [1, 2], folderId: null};

    service.moveTasks(model).subscribe();

    expect(api.post).toHaveBeenCalledWith('api/backend-configuration-pn/adhoc/tasks/move', model);
  });
});
