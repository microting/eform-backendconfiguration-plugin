import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  ControlRoundsModel,
  ControlStatusSetModel,
  ControlStatusSetRowModel,
} from '../models/compliance-status.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of ComplianceStatusController.cs (not compliance-module/status, which is the module switch). */
export const ComplianceStatusMethods = {
  Sets: `${COMPLIANCE_API_ROOT}/control-status`,
  Set: `${COMPLIANCE_API_ROOT}/control-status/sets`,
  Controls: `${COMPLIANCE_API_ROOT}/control-status/controls`,
};

/**
 * The "Status" tab (admin only; 404 while the module is off). A period is two "yyyy-MM-dd" days, both included;
 * the server refuses one that ends before it starts.
 */
@Injectable({providedIn: 'root'})
export class ComplianceStatusService {
  private apiBaseService = inject(ApiBaseService);

  /** Every live set, locked first. */
  getSets(from: string, to: string): Observable<OperationDataResult<ControlStatusSetRowModel[]>> {
    return this.apiBaseService.get(ComplianceStatusMethods.Sets, {from, to});
  }

  /** One set: property, group, area and control. */
  getSet(setId: number, from: string, to: string): Observable<OperationDataResult<ControlStatusSetModel>> {
    return this.apiBaseService.get(`${ComplianceStatusMethods.Set}/${setId}`, {from, to});
  }

  /** One control's sub-controls and its rounds in the period, newest first. */
  getRounds(linkId: number, from: string, to: string): Observable<OperationDataResult<ControlRoundsModel>> {
    return this.apiBaseService.get(`${ComplianceStatusMethods.Controls}/${linkId}/rounds`, {from, to});
  }
}
