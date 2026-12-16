import {createAction} from '@ngrx/store';
import {AdhocFiltrationModel} from './adhoc.reducer';
import {CommonPaginationState} from 'src/app/common/models';

export const adhocUpdateFilters = createAction(
  '[Adhoc] Update filters',
  (payload: AdhocFiltrationModel) => ({payload})
)

export const adhocUpdatePagination = createAction(
  '[Adhoc] Update pagination',
  (payload: CommonPaginationState) => ({payload})
)
