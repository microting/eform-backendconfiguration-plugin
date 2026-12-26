import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {AreaMatrixModel, AreaMatrixQuery} from '../models/compliance-area-matrix.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of AreaMatrixController.cs. */
export const ComplianceAreaMatrixMethods = {
  AreaMatrix: `${COMPLIANCE_API_ROOT}/area-matrix`,
};

/** "Ejendomme › Opsætning" (R5): admin only; 404 while the module is off. Provided by the page. */
@Injectable()
export class ComplianceAreaMatrixService {
  private apiBaseService = inject(ApiBaseService);

  get(query: AreaMatrixQuery): Observable<OperationDataResult<AreaMatrixModel>> {
    return this.apiBaseService.get(ComplianceAreaMatrixMethods.AreaMatrix, query);
  }
}
