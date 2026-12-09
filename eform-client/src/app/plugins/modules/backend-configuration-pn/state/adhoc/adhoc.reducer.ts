import {CommonPaginationState} from 'src/app/common/models';
import {Action, createReducer, on} from '@ngrx/store';
import {
  adhocUpdateFilters,
  adhocUpdatePagination,
} from './adhoc.actions';
import {ADHOC_DEFAULT_PERIOD, AdhocPeriodPreset} from '../../modules/adhoc/adhoc-period.util';

/** The list's four tabs (spec §18 Web 1). */
export type AdhocListTab = 'toDistribute' | 'open' | 'done' | 'archived';

/** The `tab` wire value of `POST adhoc/index` (C# `IndexTasks`): 0 Open, 1 Done, 2 Archived, 3 ToDistribute. */
export const ADHOC_TAB_TO_WIRE: Record<AdhocListTab, number> = {open: 0, done: 1, archived: 2, toDistribute: 3};

/**
 * Filter state of the Adhoc list (M6 Web 1). `tab` replaces the old status select; the facade maps it to the numeric
 * wire value. `folderId` null with `noFolder` false is "Alle opgaver". `tagLogic` drives the tag popup's OG/ELLER
 * toggle (AND/OR).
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

export interface AdhocState {
  pagination: CommonPaginationState;
  filters: AdhocFiltrationModel;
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
);

export function adhocReducer(state: AdhocState | undefined, action: Action) {
  return _adhocReducer(state, action);
}
