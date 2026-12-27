import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  WorkerFunctionChange,
  WorkerFunctionsApplyResult,
  WorkerFunctionsModel,
} from '../models/compliance-worker-functions.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of ComplianceWorkerFunctionsController.cs. */
export const ComplianceWorkerFunctionsMethods = {
  WorkerFunctions: `${COMPLIANCE_API_ROOT}/worker-functions`,
};

/** "Medarbejdere › Opsætning" (R12): admin only; 404 while the module is off. Provided by the page. */
@Injectable()
export class ComplianceWorkerFunctionsService {
  private apiBaseService = inject(ApiBaseService);

  get(): Observable<OperationDataResult<WorkerFunctionsModel>> {
    return this.apiBaseService.get(ComplianceWorkerFunctionsMethods.WorkerFunctions);
  }

  /** "Godkend og overfør": a refused cell comes back inside the result, with its reason. */
  apply(changes: WorkerFunctionChange[]): Observable<OperationDataResult<WorkerFunctionsApplyResult>> {
    return this.apiBaseService.put(ComplianceWorkerFunctionsMethods.WorkerFunctions, {changes});
  }
}
