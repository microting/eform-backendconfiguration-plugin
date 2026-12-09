import {describe, it, expect} from 'vitest';
import {adhocReducer, adhocInitialState, AdhocFiltrationModel, AdhocHistoryFiltrationModel} from './adhoc.reducer';
import {
  adhocUpdateFilters,
  adhocUpdatePagination,
  adhocUpdateHistoryFilters,
} from './adhoc.actions';
import {CommonPaginationState} from 'src/app/common/models';

describe('adhocReducer', () => {
  it('returns the initial state for an unknown action', () => {
    const state = adhocReducer(undefined, {type: '@@INIT'} as any);
    expect(state).toEqual(adhocInitialState);
  });

  it('initial state defaults to tab "open", the smart sort, page size 25, no hidden columns, period "90"', () => {
    expect(adhocInitialState.filters.tab).toBe('open');
    expect(adhocInitialState.filters.folderId).toBeNull();
    expect(adhocInitialState.filters.noFolder).toBe(false);
    expect(adhocInitialState.filters.assigneeSiteId).toBeNull();
    expect(adhocInitialState.filters.assigneeGroupId).toBeNull();
    expect('status' in adhocInitialState.filters).toBe(false);
    expect(adhocInitialState.pagination.sort).toBe('smart');
    expect(adhocInitialState.pagination.isSortDsc).toBe(false);
    expect(adhocInitialState.pagination.pageSize).toBe(25);
    expect('hiddenColumns' in adhocInitialState).toBe(false);
    // Udførte/Arkiverede period (WS-P): "90 dage" by default.
    expect(adhocInitialState.filters.period).toBe('90');
    expect(adhocInitialState.filters.periodFrom).toBeNull();
    expect(adhocInitialState.filters.periodTo).toBeNull();
    // Mockup default chip: "90 dage" (#1095).
    expect(adhocInitialState.historyFilters.periodPreset).toBe('90');
    expect(adhocInitialState.historyFilters.customFrom).toBeNull();
    expect(adhocInitialState.historyFilters.customTo).toBeNull();
  });

  describe('adhocUpdateFilters', () => {
    it('merges the payload into filters, leaving other filter fields untouched', () => {
      const payload: AdhocFiltrationModel = {
        ...adhocInitialState.filters,
        search: 'leak',
      };

      const state = adhocReducer(adhocInitialState, adhocUpdateFilters(payload));

      expect(state.filters.search).toBe('leak');
      expect(state.filters.tab).toBe('open');
      expect(state.filters.tagLogic).toBe('or');
    });

    it('does not mutate pagination or historyFilters', () => {
      const payload: AdhocFiltrationModel = {...adhocInitialState.filters, tab: 'done'};

      const state = adhocReducer(adhocInitialState, adhocUpdateFilters(payload));

      expect(state.pagination).toEqual(adhocInitialState.pagination);
      expect(state.historyFilters).toEqual(adhocInitialState.historyFilters);
    });

    it('stores the period, which survives a tab switch', () => {
      const withPeriod = adhocReducer(
        adhocInitialState,
        adhocUpdateFilters({...adhocInitialState.filters, tab: 'done', period: 'custom', periodFrom: '2026-01-01', periodTo: '2026-02-01'})
      );

      const state = adhocReducer(withPeriod, adhocUpdateFilters({...withPeriod.filters, tab: 'archived'}));

      expect(state.filters.period).toBe('custom');
      expect(state.filters.periodFrom).toBe('2026-01-01');
      expect(state.filters.periodTo).toBe('2026-02-01');
    });

    it('switching tab does not reset tagIds or search', () => {
      const withSearch = adhocReducer(
        adhocInitialState,
        adhocUpdateFilters({...adhocInitialState.filters, search: 'roof', tagIds: [1, 2]})
      );

      const state = adhocReducer(
        withSearch,
        adhocUpdateFilters({...withSearch.filters, tab: 'archived'})
      );

      expect(state.filters.tab).toBe('archived');
      expect(state.filters.search).toBe('roof');
      expect(state.filters.tagIds).toEqual([1, 2]);
    });
  });

  describe('adhocUpdatePagination', () => {
    it('merges the payload into pagination', () => {
      const payload: CommonPaginationState = {
        ...adhocInitialState.pagination,
        pageIndex: 2,
        offset: 50,
      };

      const state = adhocReducer(adhocInitialState, adhocUpdatePagination(payload));

      expect(state.pagination.pageIndex).toBe(2);
      expect(state.pagination.offset).toBe(50);
      expect(state.pagination.pageSize).toBe(25);
    });

    it('does not mutate filters or historyFilters', () => {
      const payload: CommonPaginationState = {...adhocInitialState.pagination, sort: 'Title', isSortDsc: false};

      const state = adhocReducer(adhocInitialState, adhocUpdatePagination(payload));

      expect(state.filters).toEqual(adhocInitialState.filters);
      expect(state.historyFilters).toEqual(adhocInitialState.historyFilters);
    });
  });

  describe('adhocUpdateHistoryFilters', () => {
    it('merges the payload into historyFilters', () => {
      const payload: AdhocHistoryFiltrationModel = {
        ...adhocInitialState.historyFilters,
        periodPreset: 'custom',
        customFrom: '2026-01-01',
        customTo: '2026-06-30',
      };

      const state = adhocReducer(adhocInitialState, adhocUpdateHistoryFilters(payload));

      expect(state.historyFilters.periodPreset).toBe('custom');
      expect(state.historyFilters.customFrom).toBe('2026-01-01');
      expect(state.historyFilters.customTo).toBe('2026-06-30');
    });

    it('AND-only tagIds on history filters are stored independent of the table filters tagLogic', () => {
      const state = adhocReducer(
        adhocInitialState,
        adhocUpdateHistoryFilters({...adhocInitialState.historyFilters, tagIds: [3, 4]})
      );

      expect(state.historyFilters.tagIds).toEqual([3, 4]);
      expect(state.filters.tagLogic).toBe('or');
    });

    it('does not mutate filters or pagination', () => {
      const payload: AdhocHistoryFiltrationModel = {...adhocInitialState.historyFilters, propertyId: 7};

      const state = adhocReducer(adhocInitialState, adhocUpdateHistoryFilters(payload));

      expect(state.filters).toEqual(adhocInitialState.filters);
      expect(state.pagination).toEqual(adhocInitialState.pagination);
    });
  });
});
