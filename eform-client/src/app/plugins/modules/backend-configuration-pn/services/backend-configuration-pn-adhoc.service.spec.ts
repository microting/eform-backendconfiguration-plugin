import {describe, it, expect, beforeEach, vi} from 'vitest';
import {of} from 'rxjs';
import {HttpContext} from '@angular/common/http';
import {BACKGROUND_CHECK, SKIP_LOADER} from 'src/app/common/interceptors';
import {
  BackendConfigurationPnAdhocMethods,
  BackendConfigurationPnAdhocService,
} from './backend-configuration-pn-adhoc.service';
import {AdhocTaskFiltersModel, AdhocTaskStatusFilter} from '../models';

describe('BackendConfigurationPnAdhocService', () => {
  let service: BackendConfigurationPnAdhocService;
  let apiBaseServiceSpy: any;
  let httpSpy: any;

  beforeEach(() => {
    apiBaseServiceSpy = {
      get: vi.fn(),
      post: vi.fn(),
      put: vi.fn(),
      delete: vi.fn(),
      putNoToast: vi.fn(),
      postNoToast: vi.fn(),
      postFormData: vi.fn(),
      getBlobData: vi.fn(),
      getNoToast: vi.fn(),
    };
    apiBaseServiceSpy.get.mockReturnValue(of({success: true, model: []}));
    apiBaseServiceSpy.post.mockReturnValue(of({success: true, model: {}}));
    apiBaseServiceSpy.put.mockReturnValue(of({success: true, model: {}}));
    apiBaseServiceSpy.putNoToast.mockReturnValue(of({success: true, model: {}}));
    apiBaseServiceSpy.postNoToast.mockReturnValue(of({success: true, model: {}}));
    apiBaseServiceSpy.delete.mockReturnValue(of({success: true}));
    apiBaseServiceSpy.postFormData.mockReturnValue(of({success: true, model: {}}));
    apiBaseServiceSpy.getBlobData.mockReturnValue(of(new Blob([])));
    apiBaseServiceSpy.getNoToast.mockReturnValue(of({success: true, model: {}}));
    httpSpy = {post: vi.fn(() => of({success: true, model: {}}))};
    service = new BackendConfigurationPnAdhocService(apiBaseServiceSpy, httpSpy);
  });

  describe('quiet reads', () => {
    it('getTasksQuiet_posts_index_without_loader_or_toast', () => {
      const model = {pageNumber: 1} as unknown as AdhocTaskFiltersModel;
      service.getTasksQuiet(model).subscribe();
      expect(httpSpy.post).toHaveBeenCalledTimes(1);
      const [url, body, opts] = httpSpy.post.mock.calls[0];
      expect(url).toBe('api/backend-configuration-pn/adhoc/index');
      expect(body).toBe(model);
      expect(opts.context.get(SKIP_LOADER)).toBe(true);
      expect(opts.context.get(BACKGROUND_CHECK)).toBe(true);
      expect(apiBaseServiceSpy.post).not.toHaveBeenCalled();
    });

    it('getTaskQuiet_reads_without_loader_or_toast', () => {
      service.getTaskQuiet(7).subscribe();
      const [url, params, ctx] = apiBaseServiceSpy.getNoToast.mock.calls[0];
      expect(url).toBe('api/backend-configuration-pn/adhoc/7');
      expect(params).toBeUndefined();
      expect(ctx.get(SKIP_LOADER)).toBe(true);
      expect(ctx.get(BACKGROUND_CHECK)).toBe(true);
    });
  });

  describe('getTasks', () => {
    it('POSTs the filters model to the index route', () => {
      const filters: AdhocTaskFiltersModel = {
        propertyId: 1,
        areaId: null,
        status: AdhocTaskStatusFilter.Open,
        tagIds: [3, 4],
        tagsMatchAll: false,
        searchText: 'leak',
        pageNumber: 1,
        pageSize: 25,
        sortColumn: 'CreatedAt',
        sortAscending: false,
      };

      service.getTasks(filters).subscribe();

      expect(apiBaseServiceSpy.post).toHaveBeenCalledWith(BackendConfigurationPnAdhocMethods.Index, filters);
    });
  });

  describe('getKpis', () => {
    it('sends from/to and propertyId only when set, without a toast', () => {
      service.getKpis({from: '2026-10-19', to: '2026-12-10', propertyId: 7}).subscribe();
      expect(apiBaseServiceSpy.getNoToast).toHaveBeenCalledWith('api/backend-configuration-pn/adhoc/kpis',
        {from: '2026-10-19', to: '2026-12-10', propertyId: 7}, expect.any(HttpContext));

      service.getKpis({from: '2026-10-19', to: '2026-12-10', propertyId: null}).subscribe();
      expect(apiBaseServiceSpy.getNoToast).toHaveBeenLastCalledWith('api/backend-configuration-pn/adhoc/kpis',
        {from: '2026-10-19', to: '2026-12-10'}, expect.any(HttpContext));
      expect(apiBaseServiceSpy.get).not.toHaveBeenCalled();
    });

    it('marks the call SKIP_LOADER, so the error interceptor rethrows a failed read instead of ending it silently', () => {
      service.getKpis({from: '2026-10-19', to: '2026-12-10', propertyId: null}).subscribe();
      const context: HttpContext = apiBaseServiceSpy.getNoToast.mock.lastCall[2];
      expect(context.get(SKIP_LOADER)).toBe(true);
      expect(context.get(BACKGROUND_CHECK)).toBe(false);
    });

    it('getKpisQuiet_reads_without_loader_or_toast_and_never_signs_out', () => {
      service.getKpisQuiet({from: '2026-10-19', to: '2026-12-10', propertyId: 7}).subscribe();
      const [url, params, ctx] = apiBaseServiceSpy.getNoToast.mock.lastCall;
      expect(url).toBe('api/backend-configuration-pn/adhoc/kpis');
      expect(params).toEqual({from: '2026-10-19', to: '2026-12-10', propertyId: 7});
      expect(ctx.get(SKIP_LOADER)).toBe(true);
      expect(ctx.get(BACKGROUND_CHECK)).toBe(true);

      service.getKpisQuiet({from: '2026-10-19', to: '2026-12-10', propertyId: null}).subscribe();
      expect(apiBaseServiceSpy.getNoToast.mock.lastCall[1]).toEqual({from: '2026-10-19', to: '2026-12-10'});
      expect(apiBaseServiceSpy.get).not.toHaveBeenCalled();
    });
  });

  describe('getMe', () => {
    it('GETs adhoc/me', () => {
      service.getMe().subscribe();

      expect(apiBaseServiceSpy.get).toHaveBeenCalledWith('api/backend-configuration-pn/adhoc/me');
    });
  });

  describe('getTask', () => {
    it('GETs Tasks/{id}', () => {
      service.getTask(7).subscribe();

      expect(apiBaseServiceSpy.get).toHaveBeenCalledWith(`${BackendConfigurationPnAdhocMethods.Tasks}7`);
    });
  });

  describe('createTask', () => {
    it('POSTs the create model to the base Tasks route', () => {
      const model: any = {title: 'Fix roof'};

      service.createTask(model).subscribe();

      expect(apiBaseServiceSpy.post).toHaveBeenCalledWith(BackendConfigurationPnAdhocMethods.Tasks, model);
    });
  });

  describe('updateTask', () => {
    it('PUTs the create model to Tasks/{id} without a toast', () => {
      const model: any = {title: 'Fix roof v2'};

      service.updateTask(9, model).subscribe();

      expect(apiBaseServiceSpy.putNoToast).toHaveBeenCalledWith(`${BackendConfigurationPnAdhocMethods.Tasks}9`, model);
    });
  });

  describe('setCompleted', () => {
    it('POSTs {completed, completedByWorkerId} to Tasks/{id}/completed', () => {
      service.setCompleted(9, true, 42).subscribe();

      expect(apiBaseServiceSpy.post).toHaveBeenCalledWith(
        `${BackendConfigurationPnAdhocMethods.Tasks}9/completed`,
        {completed: true, completedByWorkerId: 42}
      );
    });

    it('omits completedByWorkerId (undefined) when the caller does not pass one', () => {
      service.setCompleted(9, false).subscribe();

      expect(apiBaseServiceSpy.post).toHaveBeenCalledWith(
        `${BackendConfigurationPnAdhocMethods.Tasks}9/completed`,
        {completed: false, completedByWorkerId: undefined}
      );
    });
  });

  describe('archiveTask', () => {
    it('POSTs to Tasks/{id}/archive', () => {
      service.archiveTask(9).subscribe();

      expect(apiBaseServiceSpy.post).toHaveBeenCalledWith(`${BackendConfigurationPnAdhocMethods.Tasks}9/archive`, {});
    });
  });

  describe('reopenTask', () => {
    it('POSTs to Tasks/{id}/reopen', () => {
      service.reopenTask(9).subscribe();

      expect(apiBaseServiceSpy.post).toHaveBeenCalledWith(`${BackendConfigurationPnAdhocMethods.Tasks}9/reopen`, {});
    });
  });

  describe('M6 panel (WS-O)', () => {
    it('dispatchTask_postsBodyWithoutToast', () => {
      const body = {
        siteIds: [5],
        groupIds: [2],
        deadlineDate: '2026-12-10',
        deadlineTimeMinutes: null,
        comment: 'Husk stigen',
        expectedEditVersion: 3,
        clientRequestId: 'req-1',
      };

      service.dispatchTask(7, body).subscribe();

      expect(apiBaseServiceSpy.postNoToast).toHaveBeenCalledWith('api/backend-configuration-pn/adhoc/7/dispatch', body);
      expect(apiBaseServiceSpy.post).not.toHaveBeenCalled();
    });

    it('restoreTask_postsToRestore', () => {
      service.restoreTask(7).subscribe();

      expect(apiBaseServiceSpy.post).toHaveBeenCalledWith('api/backend-configuration-pn/adhoc/7/restore', {});
    });

    it('getGroups_sendsPropertyId', () => {
      service.getGroups(4).subscribe();

      expect(apiBaseServiceSpy.get).toHaveBeenCalledWith('api/backend-configuration-pn/adhoc/groups', {propertyId: 4});
    });
  });

  describe('deleteTask', () => {
    it('DELETEs Tasks/{id}', () => {
      service.deleteTask(9).subscribe();

      expect(apiBaseServiceSpy.delete).toHaveBeenCalledWith(`${BackendConfigurationPnAdhocMethods.Tasks}9`);
    });
  });

  describe('copyTask', () => {
    it('POSTs {includeComments} to Tasks/{id}/copy', () => {
      service.copyTask(9, true).subscribe();

      expect(apiBaseServiceSpy.post).toHaveBeenCalledWith(
        `${BackendConfigurationPnAdhocMethods.Tasks}9/copy`,
        {includeComments: true}
      );
    });
  });

  describe('addComment', () => {
    it('POSTs {text} to Tasks/{id}/comments', () => {
      service.addComment(9, 'Looks fixed now').subscribe();

      expect(apiBaseServiceSpy.post).toHaveBeenCalledWith(
        `${BackendConfigurationPnAdhocMethods.Tasks}9/comments`,
        {text: 'Looks fixed now'}
      );
    });
  });

  describe('rules', () => {
    it('getRules_getsTheRulesUrl', () => {
      service.getRules().subscribe();

      expect(apiBaseServiceSpy.get).toHaveBeenCalledWith('api/backend-configuration-pn/adhoc/rules');
    });

    it('updateSubmitOnlyRule_putsTheBodyToSubmitOnly', () => {
      const body = {enabled: true, appliesToAll: false, groupIds: [7, 9]};

      service.updateSubmitOnlyRule(body).subscribe();

      expect(apiBaseServiceSpy.put).toHaveBeenCalledTimes(1);
      const [url, sent] = apiBaseServiceSpy.put.mock.lastCall;
      expect(url).toBe('api/backend-configuration-pn/adhoc/rules/submit_only');
      expect(sent).toEqual({enabled: true, appliesToAll: false, groupIds: [7, 9]});
    });
  });

  describe('getProperties', () => {
    it('GETs the properties route', () => {
      service.getProperties().subscribe();

      expect(apiBaseServiceSpy.get).toHaveBeenCalledWith(BackendConfigurationPnAdhocMethods.Properties);
    });
  });

  describe('getAreas', () => {
    it('GETs the areas route with propertyId as a query param', () => {
      service.getAreas(3).subscribe();

      expect(apiBaseServiceSpy.get).toHaveBeenCalledWith(BackendConfigurationPnAdhocMethods.Areas, {propertyId: 3});
    });
  });

  describe('createAreas', () => {
    it('POSTs {propertyId, names} to the areas route', () => {
      service.createAreas(3, ['Stald 1', 'Stald 2']).subscribe();

      expect(apiBaseServiceSpy.post).toHaveBeenCalledWith(
        BackendConfigurationPnAdhocMethods.Areas,
        {propertyId: 3, names: ['Stald 1', 'Stald 2']}
      );
    });
  });

  describe('renameArea', () => {
    it('PUTs {name} to areas/{id}', () => {
      service.renameArea(10, 'Renamed stald').subscribe();

      expect(apiBaseServiceSpy.put).toHaveBeenCalledWith(
        `${BackendConfigurationPnAdhocMethods.Areas}/10`,
        {name: 'Renamed stald'}
      );
    });
  });

  describe('deleteArea', () => {
    it('DELETEs areas/{id}', () => {
      service.deleteArea(10).subscribe();

      expect(apiBaseServiceSpy.delete).toHaveBeenCalledWith(`${BackendConfigurationPnAdhocMethods.Areas}/10`);
    });
  });

  describe('getWorkers', () => {
    it('GETs the workers route with propertyId as a query param', () => {
      service.getWorkers(3).subscribe();

      expect(apiBaseServiceSpy.get).toHaveBeenCalledWith(BackendConfigurationPnAdhocMethods.Workers, {propertyId: 3});
    });

    it('sends no propertyId when called with null or nothing (workers across properties)', () => {
      service.getWorkers(null).subscribe();
      service.getWorkers().subscribe();

      expect(apiBaseServiceSpy.get).toHaveBeenNthCalledWith(1, BackendConfigurationPnAdhocMethods.Workers);
      expect(apiBaseServiceSpy.get).toHaveBeenNthCalledWith(2, BackendConfigurationPnAdhocMethods.Workers);
    });

    it('getWorkers(5) sends propertyId=5', () => {
      service.getWorkers(5).subscribe();

      expect(apiBaseServiceSpy.get).toHaveBeenCalledWith(BackendConfigurationPnAdhocMethods.Workers, {propertyId: 5});
    });
  });

  describe('getTags', () => {
    it('GETs the tags route', () => {
      service.getTags().subscribe();

      expect(apiBaseServiceSpy.get).toHaveBeenCalledWith(BackendConfigurationPnAdhocMethods.Tags);
    });
  });

  describe('createTag', () => {
    it('POSTs {name} to the tags route', () => {
      service.createTag('Urgent').subscribe();

      expect(apiBaseServiceSpy.post).toHaveBeenCalledWith(BackendConfigurationPnAdhocMethods.Tags, {name: 'Urgent'});
    });
  });

  describe('renameTag', () => {
    it('PUTs {name} to tags/{id}', () => {
      service.renameTag(5, 'Renamed').subscribe();

      expect(apiBaseServiceSpy.put).toHaveBeenCalledWith(
        `${BackendConfigurationPnAdhocMethods.Tags}/5`,
        {name: 'Renamed'}
      );
    });
  });

  describe('deleteTag', () => {
    it('DELETEs tags/{id}', () => {
      service.deleteTag(5).subscribe();

      expect(apiBaseServiceSpy.delete).toHaveBeenCalledWith(`${BackendConfigurationPnAdhocMethods.Tags}/5`);
    });
  });

  describe('uploadPhoto', () => {
    it('posts FormData with the file under the file key to Tasks/{id}/photos', () => {
      const file = new File(['x'], 'photo.jpg', {type: 'image/jpeg'});

      service.uploadPhoto(9, file).subscribe();

      expect(apiBaseServiceSpy.postFormData).toHaveBeenCalledTimes(1);
      const [url, body] = apiBaseServiceSpy.postFormData.mock.lastCall;
      expect(url).toBe(`${BackendConfigurationPnAdhocMethods.Tasks}9/photos`);
      expect(body).toEqual({file});
    });
  });

  describe('photoUrl', () => {
    it('returns the absolute backend path for a given photo id', () => {
      const url = service.photoUrl(17);
      expect(url).toBe(`/${BackendConfigurationPnAdhocMethods.Photos}/17`);
    });
  });

  describe('getPhotoBlob', () => {
    it('GETs the photo as a Blob (auth header attached by ApiBaseService.getBlobData)', () => {
      service.getPhotoBlob(17).subscribe();

      expect(apiBaseServiceSpy.getBlobData).toHaveBeenCalledWith(`${BackendConfigurationPnAdhocMethods.Photos}/17`);
    });
  });

  describe('removePhoto', () => {
    it('removePhoto calls DELETE adhoc/{id}/photos/{photoId}', () => {
      service.removePhoto(9, 17).subscribe();

      expect(apiBaseServiceSpy.delete).toHaveBeenCalledWith(`${BackendConfigurationPnAdhocMethods.Tasks}9/photos/17`);
    });
  });
});
