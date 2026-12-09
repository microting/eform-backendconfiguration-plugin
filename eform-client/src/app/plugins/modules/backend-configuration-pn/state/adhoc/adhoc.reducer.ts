import {CommonPaginationState} from 'src/app/common/models';
import {Action, createReducer, on} from '@ngrx/store';
import {
  adhocUpdateFilters,
  adhocUpdatePagination,
  adhocUpdateHistoryFilters,
} from './adhoc.actions';
import {ADHOC_DEFAULT_PERIOD, AdhocPeriodPreset} from '../../modules/adhoc/adhoc-period.util';

/** The list's four tabs (spec §18 Web 1). */
export type AdhocListTab = 'toDistribute' | 'open' | 'done' | 'archived';

/** The `tab` wire value of `POST adhoc/index` (C# `IndexTasks`): 0 Open, 1 Done, 2 Archived, 3 ToDistribute. */
export const ADHOC_TAB_TO_WIRE: Record<AdhocListTab, number> = {open: 0, done: 1, archived: 2, toDistribute: 3};

/**
 * Filter state of the Adhoc list (M6 Web 1). `tab` replaces the old status select; the facade maps it to the numeric
 * wire value. `folderId` null with `noFolder` false is "Alle opgaver". `tagLogic` drives the tag popup's OG/ELLER
 * toggle (AND/OR), independent of the Historik tab's AND-only tag filter.
 */
export interface AdhocFiltrationModel {
  tab: AdhocListTab;
  propertyId: number | null;
  areaId: number | null;
  tagIds: number[];
  tagLogic: 'and' | 'or';
  search: string;
  folderId: number | null;
  noFolder: boolean;
  assigneeSiteId: number | null;
  assigneeGroupId: number | null;
  /** Udførte/Arkiverede period (spec §18 Web 5); sent only on those tabs, as completedFrom/completedTo. */
  period: AdhocPeriodPreset;
  /** ISO dates, read only when `period` is 'custom'. */
  periodFrom: string | null;
  periodTo: string | null;
}

/**
 * Historik tab filter state (#1095 - mockup period chips 30/60/90 dage,
 * 6/12 måneder, Egen periode; default '90'; no 24-month option). The
 * resolved date range is DERIVED from the preset at fetch time, never
 * stored - only the custom range's raw inputs persist (mirroring the
 * mockup's `historyState`, with ngrx replacing its localStorage). `tagIds`
 * here is AND-only per the mockup's «Tags i historik (OG)» - unlike
 * `AdhocFiltrationModel.tagLogic`.
 */
export interface AdhocHistoryFiltrationModel {
  periodPreset: '30' | '60' | '90' | '6m' | '12m' | 'custom';
  /** ISO date, only meaningful when `periodPreset` === 'custom'. */
  customFrom: string | null;
  customTo: string | null;
  propertyId: number | null;
  areaId: number | null;
  tagIds: number[];
}

export interface AdhocState {
  pagination: CommonPaginationState;
  filters: AdhocFiltrationModel;
  historyFilters: AdhocHistoryFiltrationModel;
}

export const adhocInitialState: AdhocState = {
  pagination: {
    pageSize: 25,
    sort: 'smart',
    isSortDsc: false,
    offset: 0,
    pageIndex: 0,
    total: 0,
  },
  filters: {
    tab: 'open',
    propertyId: null,
    areaId: null,
    tagIds: [],
    tagLogic: 'or',
    search: '',
    folderId: null,
    noFolder: false,
    assigneeSiteId: null,
    assigneeGroupId: null,
    period: ADHOC_DEFAULT_PERIOD,
    periodFrom: null,
    periodTo: null,
  },
  historyFilters: {
    periodPreset: '90',
    customFrom: null,
    customTo: null,
    propertyId: null,
    areaId: null,
    tagIds: [],
  },
};

export const _adhocReducer = createReducer(
  adhocInitialState,
  on(adhocUpdateFilters, (state, {payload}) => ({
      ...state,
      filters: {...state.filters, ...payload},
    }
  )),
  on(adhocUpdatePagination, (state, {payload}) => ({
      ...state,
      pagination: {...state.pagination, ...payload},
    }
  )),
  on(adhocUpdateHistoryFilters, (state, {payload}) => ({
      ...state,
      historyFilters: {...state.historyFilters, ...payload},
    }
  )),
);

export function adhocReducer(state: AdhocState | undefined, action: Action) {
  return _adhocReducer(state, action);
}
