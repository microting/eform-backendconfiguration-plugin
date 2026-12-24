import {describe, it, expect, beforeEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {of, throwError} from 'rxjs';
import {HttpErrorResponse} from '@angular/common/http';
import {AdhocStateService, isAdhocLeaderRole} from './adhoc-state.service';
import {
  ADHOC_TAB_TO_WIRE,
  AdhocListTab,
  adhocInitialState,
  selectAdhocFilters,
  selectAdhocPagination,
} from '../../../../state';

/**
 * Spy-store + spy-service unit test for `AdhocStateService` (M5/F5).
 * Authored, not run - jest runs from the host frontend only (repo
 * convention; see the F1-F4 report / `adhoc.reducer.spec.ts` for the same
 * caveat on this milestone).
 */
describe('AdhocStateService', () => {
  let service: AdhocStateService;
  let storeSpy: {select: Mock; dispatch: Mock};
  let adhocServiceSpy: any;

  function buildService(): AdhocStateService {
    // Constructed directly (not via TestBed), mirroring
    // backend-configuration-pn-adhoc.service.spec.ts's own pattern of
    // spying the constructor dependencies rather than bootstrapping a
    // TestBed module.
    return new AdhocStateService(storeSpy as any, adhocServiceSpy);
  }

  beforeEach(() => {
    storeSpy = {
      // Match selectors by identity — the memoized functions createSelector
      // returns do not stringify to anything containing the selector name,
      // so toString()-based matching silently returns undefined for all
      // three slices.
      select: vi.fn().mockImplementation((selector: any) => {
        if (selector === selectAdhocFilters) {
          return of(adhocInitialState.filters);
        }
        if (selector === selectAdhocPagination) {
          return of(adhocInitialState.pagination);
        }
        return of(undefined);
      }),
      dispatch: vi.fn(),
    };
    adhocServiceSpy = {
      getTasks: vi.fn(),
      getTasksQuiet: vi.fn(),
      getProperties: vi.fn(),
      getTags: vi.fn(),
      getAreas: vi.fn(),
      getWorkers: vi.fn(),
      getGroups: vi.fn(),
      createAreas: vi.fn(),
      renameArea: vi.fn(),
      deleteArea: vi.fn(),
      getMe: vi.fn(),
      getKpis: vi.fn(),
      getKpisQuiet: vi.fn(),
    };
    service = buildService();
  });

  describe('getKpis (WS-U)', () => {
    it('uses the tenant today and the list property filter', () => {
      adhocServiceSpy.getKpis.mockReturnValue(of({success: true, model: {}}));
      service.tenantTimeZone = 'Europe/Copenhagen';
      // 23:30 UTC on Saturday the 12th is already Sunday the 13th in Copenhagen: still ISO week 50.
      service.now = () => new Date('2026-12-12T23:30:00Z');
      service.currentFilters = {...adhocInitialState.filters, propertyId: 4};

      service.getKpis();

      expect(adhocServiceSpy.getKpis).toHaveBeenCalledWith({from: '2026-10-19', to: '2026-12-13', propertyId: 4});
    });

    it('sends no property when the list shows all properties', () => {
      adhocServiceSpy.getKpis.mockReturnValue(of({success: true, model: {}}));
      service.now = () => new Date('2026-12-10T10:00:00Z');
      service.currentFilters = {...adhocInitialState.filters, propertyId: null};

      service.getKpis();

      expect(adhocServiceSpy.getKpis).toHaveBeenCalledWith({from: '2026-10-19', to: '2026-12-10', propertyId: null});
    });

    it('getKpisQuiet sends the same query through the quiet read', () => {
      adhocServiceSpy.getKpisQuiet.mockReturnValue(of({success: true, model: {}}));
      service.now = () => new Date('2026-12-10T10:00:00Z');
      service.currentFilters = {...adhocInitialState.filters, propertyId: 4};

      service.getKpisQuiet();

      expect(adhocServiceSpy.getKpisQuiet).toHaveBeenCalledWith({from: '2026-10-19', to: '2026-12-10', propertyId: 4});
      expect(adhocServiceSpy.getKpis).not.toHaveBeenCalled();
    });
  });

  describe('getTasksQuiet', () => {
    it('getTasksQuiet_dispatches_the_total_like_getTasks', () => {
      adhocServiceSpy.getTasksQuiet.mockReturnValue(of({success: true, model: {total: 42} as any}));
      service.getTasksQuiet().subscribe();
      expect(adhocServiceSpy.getTasksQuiet).toHaveBeenCalledTimes(1);
      expect(adhocServiceSpy.getTasks).not.toHaveBeenCalled();
      expect(storeSpy.dispatch).toHaveBeenCalledWith(
        expect.objectContaining({type: '[Adhoc] Update pagination', payload: expect.objectContaining({total: 42})}));
    });
  });

  describe('getTasks (wire-model mapping)', () => {
    it('buildFiltersModel_sendsTabNumberAndNullStatus (each of the four tabs)', () => {
      adhocServiceSpy.getTasks.mockReturnValue(of({success: true, model: {} as any}));
      const expected: Record<AdhocListTab, number> = {open: 0, done: 1, archived: 2, toDistribute: 3};
      for (const tab of Object.keys(expected) as AdhocListTab[]) {
        service.currentFilters = {...adhocInitialState.filters, tab};
        service.getTasks();
        const sentModel = adhocServiceSpy.getTasks.mock.lastCall[0];
        expect(sentModel.tab).toBe(expected[tab]);
        expect(sentModel.status).toBeNull();
      }
      expect(ADHOC_TAB_TO_WIRE).toEqual(expected);
    });

    it('sends the smart sort and includeSubfolders by default ("Alle opgaver")', () => {
      adhocServiceSpy.getTasks.mockReturnValue(of({success: true, model: {} as any}));
      service.getTasks();
      const sentModel = adhocServiceSpy.getTasks.mock.lastCall[0];
      expect(sentModel.sortColumn).toBe('smart');
      expect(sentModel.folderId).toBeNull();
      expect(sentModel.noFolder).toBe(false);
      expect(sentModel.includeSubfolders).toBe(true);
    });

    it('assigneeFilter_isSent', () => {
      adhocServiceSpy.getTasks.mockReturnValue(of({success: true, model: {} as any}));
      service.currentFilters = {...adhocInitialState.filters, assigneeSiteId: 7, assigneeGroupId: 3};
      service.getTasks();
      const sentModel = adhocServiceSpy.getTasks.mock.lastCall[0];
      expect(sentModel.assigneeSiteId).toBe(7);
      expect(sentModel.assigneeGroupId).toBe(3);
    });

    it('maps pageIndex (0-based) to pageNumber (1-based, per AdhocTaskFiltersModel.PageNumber default 1)', () => {
      adhocServiceSpy.getTasks.mockReturnValue(of({success: true, model: {} as any}));
      service.currentPagination = {...service.currentPagination, pageIndex: 2, pageSize: 25};
      service.getTasks();
      const sentModel = adhocServiceSpy.getTasks.mock.lastCall[0];
      expect(sentModel.pageNumber).toBe(3);
      expect(sentModel.pageSize).toBe(25);
    });

    it('maps tagLogic "and"/"or" to tagsMatchAll true/false', () => {
      adhocServiceSpy.getTasks.mockReturnValue(of({success: true, model: {} as any}));
      service.currentFilters = {...service.currentFilters, tagLogic: 'and', tagIds: [1, 2]};
      service.getTasks();
      let sentModel = adhocServiceSpy.getTasks.mock.lastCall[0];
      expect(sentModel.tagsMatchAll).toBe(true);
      expect(sentModel.tagIds).toEqual([1, 2]);

      service.currentFilters = {...service.currentFilters, tagLogic: 'or'};
      service.getTasks();
      sentModel = adhocServiceSpy.getTasks.mock.lastCall[0];
      expect(sentModel.tagsMatchAll).toBe(false);
    });

    it('dispatches the fetched total into the pagination state (I2: eform-pagination [length])', () => {
      adhocServiceSpy.getTasks.mockReturnValue(
        of({success: true, model: {total: 42, entities: [], openCount: 0, completedCount: 0, archivedCount: 0} as any})
      );
      service.getTasks().subscribe();
      expect(storeSpy.dispatch).toHaveBeenCalled();
      const dispatched = storeSpy.dispatch.mock.lastCall[0];
      expect(dispatched.type).toBe('[Adhoc] Update pagination');
      expect(dispatched.payload.total).toBe(42);
    });

    it('does not dispatch pagination state when the request fails', () => {
      adhocServiceSpy.getTasks.mockReturnValue(of({success: false} as any));
      service.getTasks().subscribe();
      expect(storeSpy.dispatch).not.toHaveBeenCalled();
    });

    it('maps isSortDsc to sortAscending (inverted)', () => {
      adhocServiceSpy.getTasks.mockReturnValue(of({success: true, model: {} as any}));
      service.currentPagination = {...service.currentPagination, isSortDsc: true, sort: 'Title'};
      service.getTasks();
      const sentModel = adhocServiceSpy.getTasks.mock.lastCall[0];
      expect(sentModel.sortAscending).toBe(false);
      expect(sentModel.sortColumn).toBe('Title');
    });
  });

  describe('period (Udførte/Arkiverede, WS-P)', () => {
    beforeEach(() => {
      adhocServiceSpy.getTasks.mockReturnValue(of({success: true, model: {} as any}));
      // 2026-12-08 13:00 in Copenhagen.
      service.now = () => new Date('2026-12-08T12:00:00Z');
    });

    it('period_sentOnlyOnDoneAndArchived', () => {
      const sent: Record<AdhocListTab, [string | null, string | null]> = {} as any;
      for (const tab of ['toDistribute', 'open', 'done', 'archived'] as AdhocListTab[]) {
        service.currentFilters = {...adhocInitialState.filters, tab};
        service.getTasks();
        const m = adhocServiceSpy.getTasks.mock.lastCall[0];
        sent[tab] = [m.completedFrom, m.completedTo];
      }
      expect(sent.toDistribute).toEqual([null, null]);
      expect(sent.open).toEqual([null, null]);
      expect(sent.done).toEqual(['2026-09-10', '2026-12-08']);
      expect(sent.archived).toEqual(['2026-09-10', '2026-12-08']);
    });

    it('sends the custom range as stored', () => {
      service.currentFilters = {...adhocInitialState.filters, tab: 'done', period: 'custom', periodFrom: '2026-01-01', periodTo: '2026-02-01'};
      service.getTasks();
      const m = adhocServiceSpy.getTasks.mock.lastCall[0];
      expect([m.completedFrom, m.completedTo]).toEqual(['2026-01-01', '2026-02-01']);
    });

    it('buildFiltersModel_usesTenantToday', () => {
      // 2026-12-08 12:30 UTC is already 2026-12-09 01:30 in Auckland.
      service.now = () => new Date('2026-12-08T12:30:00Z');
      adhocServiceSpy.getMe.mockReturnValue(of({success: true, model: {role: 'owner', timeZone: 'Pacific/Auckland'}}));
      service.getMe().subscribe();
      expect(service.tenantTimeZone).toBe('Pacific/Auckland');

      service.currentFilters = {...adhocInitialState.filters, tab: 'done', period: '30'};
      service.getTasks();
      const m = adhocServiceSpy.getTasks.mock.lastCall[0];
      expect(m.completedTo).toBe('2026-12-09');
      expect(m.completedFrom).toBe('2026-11-10');
    });

    it('falls back to Copenhagen without a zone, and reset restores it', () => {
      adhocServiceSpy.getMe.mockReturnValue(of({success: true, model: {role: 'owner'}}));
      service.getMe().subscribe();
      expect(service.tenantTimeZone).toBe('Europe/Copenhagen');

      service.tenantTimeZone = 'Pacific/Auckland';
      service.resetReferenceData();
      expect(service.tenantTimeZone).toBe('Europe/Copenhagen');
    });

    it('selectPeriod_resetsToFirstPage', () => {
      service.currentFilters = {...adhocInitialState.filters, tab: 'done'};
      service.currentPagination = {...adhocInitialState.pagination, pageIndex: 3, offset: 75};

      service.selectPeriod({period: '30', periodFrom: null, periodTo: null});

      expect(storeSpy.dispatch.mock.calls[0][0].payload.period).toBe('30');
      expect(storeSpy.dispatch.mock.calls[0][0].payload.tab).toBe('done');
      expect(storeSpy.dispatch.mock.calls[1][0].payload.pageIndex).toBe(0);
      expect(storeSpy.dispatch.mock.calls[1][0].payload.offset).toBe(0);
    });

    it('markAccessDenied sets the flag on a 403 only', () => {
      expect(service.markAccessDenied(new HttpErrorResponse({status: 500}))).toBe(false);
      expect(service.accessDenied).toBe(false);
      expect(service.markAccessDenied(new HttpErrorResponse({status: 403}))).toBe(true);
      expect(service.accessDenied).toBe(true);
    });

    it('isAdhocLeaderRole_cases', () => {
      for (const role of ['owner', 'adhoc', 'leader'] as const) {
        expect(isAdhocLeaderRole({role} as any)).toBe(true);
      }
      for (const role of ['employee', 'none'] as const) {
        expect(isAdhocLeaderRole({role} as any)).toBe(false);
      }
      expect(isAdhocLeaderRole(null)).toBe(false);
      expect(isAdhocLeaderRole(undefined)).toBe(false);
    });
  });

  describe('selectTab', () => {
    it('selectTab_resetsSortToSmartAndPageToFirst', () => {
      service.currentPagination = {...service.currentPagination, sort: 'Title', isSortDsc: true, pageIndex: 3, offset: 75};

      service.selectTab('done');

      const filtersDispatch = storeSpy.dispatch.mock.calls[0][0];
      const paginationDispatch = storeSpy.dispatch.mock.calls[1][0];
      expect(filtersDispatch.payload.tab).toBe('done');
      expect(paginationDispatch.payload).toEqual(
        expect.objectContaining({sort: 'smart', isSortDsc: false, pageIndex: 0, offset: 0})
      );
    });
  });

  describe('selectFolder', () => {
    it('selectFolder_noFolder_sendsNoFolderTrueAndNullFolderId', () => {
      service.currentFilters = {...adhocInitialState.filters, folderId: 4};

      service.selectFolder({folderId: 4, noFolder: true});

      const filtersDispatch = storeSpy.dispatch.mock.calls[0][0];
      expect(filtersDispatch.payload.noFolder).toBe(true);
      expect(filtersDispatch.payload.folderId).toBeNull();
    });

    it('a folder sets folderId and clears noFolder', () => {
      service.currentFilters = {...adhocInitialState.filters, noFolder: true};

      service.selectFolder({folderId: 9, noFolder: false});

      const filtersDispatch = storeSpy.dispatch.mock.calls[0][0];
      expect(filtersDispatch.payload.folderId).toBe(9);
      expect(filtersDispatch.payload.noFolder).toBe(false);
    });
  });

  describe('onSortTable', () => {
    it('resets pageIndex/offset to 0 and dispatches the new sort', () => {
      service.currentPagination = {...service.currentPagination, sort: 'CreatedAt', isSortDsc: true, pageIndex: 3, offset: 75};
      service.onSortTable('Title');
      expect(storeSpy.dispatch).toHaveBeenCalled();
      const dispatched = storeSpy.dispatch.mock.lastCall[0];
      expect(dispatched.payload.sort).toBe('Title');
      expect(dispatched.payload.isSortDsc).toBe(false);
      expect(dispatched.payload.pageIndex).toBe(0);
      expect(dispatched.payload.offset).toBe(0);
    });
  });

  describe('changePage', () => {
    it('derives pageIndex from offset/pageSize', () => {
      service.changePage({total: 100, pageSize: 25, offset: 50});
      const dispatched = storeSpy.dispatch.mock.lastCall[0];
      expect(dispatched.payload.pageIndex).toBe(2);
      expect(dispatched.payload.offset).toBe(50);
      expect(dispatched.payload.pageSize).toBe(25);
    });
  });

  describe('updateFilters', () => {
    it('dispatches the merged filters and resets pagination to page 1', () => {
      service.currentPagination = {...service.currentPagination, pageIndex: 4, offset: 100};
      service.updateFilters({search: 'roof'});
      expect(storeSpy.dispatch).toHaveBeenCalledTimes(2);
      const filtersDispatch = storeSpy.dispatch.mock.calls[0][0];
      const paginationDispatch = storeSpy.dispatch.mock.calls[1][0];
      expect(filtersDispatch.payload.search).toBe('roof');
      expect(paginationDispatch.payload.pageIndex).toBe(0);
      expect(paginationDispatch.payload.offset).toBe(0);
    });

    it('is a no-op when the merged filters are unchanged', () => {
      service.updateFilters({search: service.currentFilters.search});
      expect(storeSpy.dispatch).not.toHaveBeenCalled();
    });
  });

  describe('reference data caches', () => {
    it('loadProperties/loadTags populate the facade fields from the response model', () => {
      adhocServiceSpy.getProperties.mockReturnValue(of({success: true, model: [{id: 1, name: 'Gård Nord'}]}));
      adhocServiceSpy.getTags.mockReturnValue(of({success: true, model: [{id: 1, name: 'Vedligehold', isUserTag: false}]}));

      service.loadProperties().subscribe();
      service.loadTags().subscribe();

      expect(service.properties).toEqual([{id: 1, name: 'Gård Nord'}]);
      expect(service.tags).toEqual([{id: 1, name: 'Vedligehold', isUserTag: false}]);
    });

    it('getAreasForProperty/getWorkersForProperty cache per propertyId (second call does not re-hit the service)', () => {
      adhocServiceSpy.getAreas.mockReturnValue(of({success: true, model: [{id: 10, propertyId: 1, name: 'Stald 1'}]}));
      adhocServiceSpy.getWorkers.mockReturnValue(of({success: true, model: [{workerId: 100, displayName: 'Mette Hansen', propertyIds: [1]}]}));

      service.getAreasForProperty(1).subscribe();
      service.getAreasForProperty(1).subscribe();
      service.getWorkersForProperty(1).subscribe();
      service.getWorkersForProperty(1).subscribe();

      expect(adhocServiceSpy.getAreas).toHaveBeenCalledTimes(1);
      expect(adhocServiceSpy.getWorkers).toHaveBeenCalledTimes(1);
      expect(service.getCachedAreas(1)).toEqual([{id: 10, propertyId: 1, name: 'Stald 1'}]);
      expect(service.getCachedWorkers(1)).toEqual([{workerId: 100, displayName: 'Mette Hansen', propertyIds: [1]}]);
    });

    it('getAllWorkers_isCachedUntilReset', () => {
      adhocServiceSpy.getWorkers.mockReturnValue(of({success: true, model: [{workerId: 100, displayName: 'Jane Doe', propertyIds: [1, 2]}]}));
      let workers: any[] = [];

      service.getAllWorkers().subscribe((w) => (workers = w));
      service.getAllWorkers().subscribe();
      expect(adhocServiceSpy.getWorkers).toHaveBeenCalledTimes(1);
      expect(adhocServiceSpy.getWorkers).toHaveBeenCalledWith(null);
      expect(workers.map((w) => w.displayName)).toEqual(['Jane Doe']);

      service.resetReferenceData();
      service.getAllWorkers().subscribe();
      expect(adhocServiceSpy.getWorkers).toHaveBeenCalledTimes(2);
    });

    it('getGroupsForProperty_isCachedPerProperty_untilReset', () => {
      adhocServiceSpy.getGroups.mockReturnValue(of({success: true, model: [{id: 3, name: 'Teknik', memberSiteIds: [100]}]}));
      let groups: any[] = [];

      service.getGroupsForProperty(1).subscribe((g) => (groups = g));
      service.getGroupsForProperty(1).subscribe();
      expect(adhocServiceSpy.getGroups).toHaveBeenCalledTimes(1);
      expect(adhocServiceSpy.getGroups).toHaveBeenCalledWith(1);
      expect(groups.map((g) => g.name)).toEqual(['Teknik']);

      service.getGroupsForProperty(2).subscribe();
      expect(adhocServiceSpy.getGroups).toHaveBeenCalledTimes(2);

      service.resetReferenceData();
      service.getGroupsForProperty(1).subscribe();
      expect(adhocServiceSpy.getGroups).toHaveBeenCalledTimes(3);
    });

    it('getGroupsForProperty_failure_givesEmptyList', () => {
      adhocServiceSpy.getGroups.mockReturnValue(of({success: false, message: 'nope'}));
      let groups: any[] | undefined;

      service.getGroupsForProperty(1).subscribe((g) => (groups = g));

      expect(groups).toEqual([]);
      adhocServiceSpy.getGroups.mockReturnValue(throwError(() => new Error('down')));
      service.getGroupsForProperty(1).subscribe((g) => (groups = g));
      expect(groups).toEqual([]);
      expect(adhocServiceSpy.getGroups).toHaveBeenCalledTimes(2);
    });

    it('resetReferenceData clears every cache', () => {
      adhocServiceSpy.getAreas.mockReturnValue(of({success: true, model: [{id: 10, propertyId: 1, name: 'Stald 1'}]}));
      service.getAreasForProperty(1).subscribe();
      service.properties = [{id: 1, name: 'Gård Nord'}];
      service.tags = [{id: 1, name: 'Vedligehold', isUserTag: false}];

      service.resetReferenceData();

      expect(service.properties).toEqual([]);
      expect(service.tags).toEqual([]);
      expect(service.getCachedAreas(1)).toEqual([]);
    });
  });

  describe('area mutations (active cache refresh)', () => {
    it('createAreas overwrites the cache from the create response (not merely invalidating it)', () => {
      adhocServiceSpy.getAreas.mockReturnValue(of({success: true, model: [{id: 10, propertyId: 1, name: 'Stald 1'}]}));
      service.getAreasForProperty(1).subscribe();
      expect(service.getCachedAreas(1)).toEqual([{id: 10, propertyId: 1, name: 'Stald 1'}]);

      adhocServiceSpy.createAreas.mockReturnValue(
        of({success: true, model: [{id: 10, propertyId: 1, name: 'Stald 1'}, {id: 11, propertyId: 1, name: 'Stald 2'}]})
      );
      service.createAreas(1, ['Stald 2']).subscribe();

      expect(adhocServiceSpy.createAreas).toHaveBeenCalledWith(1, ['Stald 2']);
      expect(service.getCachedAreas(1)).toEqual([
        {id: 10, propertyId: 1, name: 'Stald 1'},
        {id: 11, propertyId: 1, name: 'Stald 2'},
      ]);
    });

    it('createAreas leaves the cache untouched (does not poison it with []) when the create reports failure', () => {
      adhocServiceSpy.getAreas.mockReturnValue(of({success: true, model: [{id: 10, propertyId: 1, name: 'Stald 1'}]}));
      service.getAreasForProperty(1).subscribe();
      expect(service.getCachedAreas(1)).toEqual([{id: 10, propertyId: 1, name: 'Stald 1'}]);

      adhocServiceSpy.createAreas.mockReturnValue(of({success: false, model: null}));
      let emitted: any;
      service.createAreas(1, ['Stald 2']).subscribe((areas) => (emitted = areas));

      expect(emitted).toEqual([]);
      expect(service.getCachedAreas(1)).toEqual([{id: 10, propertyId: 1, name: 'Stald 1'}]);
    });

    it('renameArea re-fetches via getAreas and overwrites the cache with the fresh list (active refresh, not invalidate-only)', () => {
      adhocServiceSpy.getAreas.mockReturnValue(of({success: true, model: [{id: 10, propertyId: 1, name: 'Stald 1'}]}));
      service.getAreasForProperty(1).subscribe();
      expect(service.getCachedAreas(1)).toEqual([{id: 10, propertyId: 1, name: 'Stald 1'}]);

      adhocServiceSpy.renameArea.mockReturnValue(of({success: true, model: {id: 10, propertyId: 1, name: 'Stald renamed'}}));
      adhocServiceSpy.getAreas.mockReturnValue(of({success: true, model: [{id: 10, propertyId: 1, name: 'Stald renamed'}]}));

      let result: boolean | undefined;
      service.renameArea(1, 10, 'Stald renamed').subscribe((success) => (result = success));

      expect(adhocServiceSpy.renameArea).toHaveBeenCalledWith(10, 'Stald renamed');
      // Cache is not merely cleared - it is repopulated with the re-fetched entities.
      expect(adhocServiceSpy.getAreas).toHaveBeenCalledWith(1);
      expect(service.getCachedAreas(1)).toEqual([{id: 10, propertyId: 1, name: 'Stald renamed'}]);
      expect(result).toBe(true);
    });

    it('deleteArea re-fetches via getAreas and overwrites the cache with the fresh list (active refresh, not invalidate-only)', () => {
      adhocServiceSpy.getAreas.mockReturnValue(
        of({success: true, model: [{id: 10, propertyId: 1, name: 'Stald 1'}, {id: 11, propertyId: 1, name: 'Stald 2'}]})
      );
      service.getAreasForProperty(1).subscribe();
      expect(service.getCachedAreas(1).length).toBe(2);

      adhocServiceSpy.deleteArea.mockReturnValue(of({success: true}));
      adhocServiceSpy.getAreas.mockReturnValue(of({success: true, model: [{id: 11, propertyId: 1, name: 'Stald 2'}]}));

      let result: boolean | undefined;
      service.deleteArea(1, 10).subscribe((success) => (result = success));

      expect(adhocServiceSpy.deleteArea).toHaveBeenCalledWith(10);
      expect(adhocServiceSpy.getAreas).toHaveBeenCalledWith(1);
      expect(service.getCachedAreas(1)).toEqual([{id: 11, propertyId: 1, name: 'Stald 2'}]);
      expect(result).toBe(true);
    });

    it('renameArea propagates failure while still refreshing the cache', () => {
      adhocServiceSpy.renameArea.mockReturnValue(of({success: false}));
      adhocServiceSpy.getAreas.mockReturnValue(of({success: true, model: [{id: 10, propertyId: 1, name: 'Stald 1'}]}));

      let result: boolean | undefined;
      service.renameArea(1, 10, 'x').subscribe((success) => (result = success));

      expect(result).toBe(false);
      expect(service.getCachedAreas(1)).toEqual([{id: 10, propertyId: 1, name: 'Stald 1'}]);
    });
  });
});
