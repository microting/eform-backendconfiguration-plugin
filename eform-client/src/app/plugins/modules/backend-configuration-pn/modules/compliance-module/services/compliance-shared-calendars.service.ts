import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  SharedCalendarModel,
  SharedCalendarRange,
  SharedCalendarRowModel,
} from '../../../public/shared-calendar/shared-calendar.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of ComplianceSharedCalendarController.cs. */
export const ComplianceSharedCalendarsMethods = {
  SharedCalendars: `${COMPLIANCE_API_ROOT}/shared-calendars`,
};

/**
 * The tab "Kalender": the properties with their control sets, and a property's shared calendar in the admin's
 * language (admin only; 404 while the module is off).
 */
@Injectable({providedIn: 'root'})
export class ComplianceSharedCalendarsService {
  private apiBaseService = inject(ApiBaseService);

  getSharedCalendars(): Observable<OperationDataResult<SharedCalendarRowModel[]>> {
    return this.apiBaseService.get(ComplianceSharedCalendarsMethods.SharedCalendars);
  }

  /** The range must be Monday to Sunday, at most six weeks, inside the browse window (400 otherwise). */
  getSharedCalendar(propertyId: number, range: SharedCalendarRange):
    Observable<OperationDataResult<SharedCalendarModel>> {
    return this.apiBaseService.get(`${ComplianceSharedCalendarsMethods.SharedCalendars}/${propertyId}`,
      {from: range.from, to: range.to});
  }
}
