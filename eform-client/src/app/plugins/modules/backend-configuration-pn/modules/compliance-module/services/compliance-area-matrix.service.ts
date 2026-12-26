import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  AreaMatrixApplyResult,
  AreaMatrixCellArea,
  AreaMatrixChangeModel,
  AreaMatrixModel,
  AreaMatrixQuery,
} from '../models/compliance-area-matrix.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of AreaMatrixController.cs. */
export const ComplianceAreaMatrixMethods = {
  AreaMatrix: `${COMPLIANCE_API_ROOT}/area-matrix`,
  Cell: `${COMPLIANCE_API_ROOT}/area-matrix/cell`,
};

/** "Ejendomme › Opsætning" (R5, N3): admin only; 404 while the module is off. Provided by the page. */
@Injectable()
export class ComplianceAreaMatrixService {
  private apiBaseService = inject(ApiBaseService);

  get(query: AreaMatrixQuery): Observable<OperationDataResult<AreaMatrixModel>> {
    return this.apiBaseService.get(ComplianceAreaMatrixMethods.AreaMatrix, query);
  }

  /** The areas one cell counts, for the cell dialog. */
  cell(propertyId: number, typeId: number): Observable<OperationDataResult<AreaMatrixCellArea[]>> {
    return this.apiBaseService.get(ComplianceAreaMatrixMethods.Cell, {propertyId, typeId});
  }

  /** "Godkend og overfør": a refused cell comes back inside the result, with its reason. */
  apply(changes: AreaMatrixChangeModel[]): Observable<OperationDataResult<AreaMatrixApplyResult>> {
    return this.apiBaseService.put(ComplianceAreaMatrixMethods.AreaMatrix, {changes});
  }
}
