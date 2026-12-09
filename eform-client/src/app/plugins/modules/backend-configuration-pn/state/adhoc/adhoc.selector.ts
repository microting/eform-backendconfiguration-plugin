import {
  BackendConfigurationState,
} from '../';
import {createSelector} from '@ngrx/store';

const selectBackendConfigurationPn =
  (state: {backendConfigurationPn: BackendConfigurationState}) => state.backendConfigurationPn;
export const selectAdhoc =
    createSelector(selectBackendConfigurationPn, (state) => state.adhocState);
export const selectAdhocPagination =
    createSelector(selectAdhoc, (state) => state.pagination);
export const selectAdhocPaginationSort =
    createSelector(selectAdhoc, (state) => state.pagination.sort);
export const selectAdhocPaginationIsSortDsc =
    createSelector(selectAdhoc, (state) => state.pagination.isSortDsc ? 'desc' : 'asc');
export const selectAdhocFilters =
    createSelector(selectAdhoc, (state) => state.filters);
export const selectAdhocTab =
    createSelector(selectAdhoc, (state) => state.filters.tab);
export const selectAdhocHistoryFilters =
    createSelector(selectAdhoc, (state) => state.historyFilters);
