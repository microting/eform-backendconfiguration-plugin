import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {LogbookListItemModel, LogbookPlacementModel} from '../models/compliance-logbooks.models';

const ROOT = 'api/backend-configuration-pn/compliance-module';

/** Routes of ComplianceLogbooksController.cs. */
export const ComplianceLogbooksMethods = {
  Logbooks: `${ROOT}/logbooks`,
};

/**
 * Program's logbooks and their placements on properties (admin only; 404 while the module or the logbook switch is
 * off). Injected only by the logbook rail and the placements dialog, which exist only while logbooks are on.
 */
@Injectable({providedIn: 'root'})
export class ComplianceLogbooksService {
  private apiBaseService = inject(ApiBaseService);

  getLogbooks(): Observable<OperationDataResult<LogbookListItemModel[]>> {
    return this.apiBaseService.get(ComplianceLogbooksMethods.Logbooks);
  }

  /** Every live property, with whether the logbook is placed there and its entry count. */
  getPlacements(templateId: number): Observable<OperationDataResult<LogbookPlacementModel[]>> {
    return this.apiBaseService.get(`${ComplianceLogbooksMethods.Logbooks}/${templateId}/placements`);
  }

  /** All or nothing: the ticked properties are placed, every other placement is removed. Answers the new list. */
  updatePlacements(templateId: number, propertyIds: number[]): Observable<OperationDataResult<LogbookPlacementModel[]>> {
    return this.apiBaseService.put(`${ComplianceLogbooksMethods.Logbooks}/${templateId}/placements`, {propertyIds});
  }
}
