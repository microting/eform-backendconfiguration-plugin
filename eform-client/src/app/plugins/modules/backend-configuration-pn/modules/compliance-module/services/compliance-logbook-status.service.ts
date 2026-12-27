import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {LogbookStatusEntryModel, LogbookStatusRowModel} from '../models/compliance-logbooks.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of ComplianceLogbookStatusController.cs. */
export const ComplianceLogbookStatusMethods = {
  Logbooks: `${COMPLIANCE_API_ROOT}/control-status/logbooks`,
};

/**
 * Status's logbook packs (admin only; 404 while the module or the logbook switch is off). Injected only by the
 * logbook status panel, which exists only while logbooks are on. A period is two "yyyy-MM-dd" days, both included.
 */
@Injectable({providedIn: 'root'})
export class ComplianceLogbookStatusService {
  private apiBaseService = inject(ApiBaseService);

  getLogbooks(from: string, to: string): Observable<OperationDataResult<LogbookStatusRowModel[]>> {
    return this.apiBaseService.get(ComplianceLogbookStatusMethods.Logbooks, {from, to});
  }

  /** The logbook's submitted entries of the period, newest first. */
  getEntries(templateId: number, from: string, to: string): Observable<OperationDataResult<LogbookStatusEntryModel[]>> {
    return this.apiBaseService.get(`${ComplianceLogbookStatusMethods.Logbooks}/${templateId}/entries`, {from, to});
  }
}
