import {Injectable} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  NotificationLogDevicesModel,
  NotificationLogFilterOptionsModel,
  NotificationLogListModel,
  NotificationLogRequestModel,
  NotificationLogStatusModel,
  NotificationLogSummaryModel,
} from '../models';

export const NotificationLogMethods = {
  Base: 'api/backend-configuration-pn/notification-log',
};

/**
 * Notification dashboard, phase 1 (admin only, read-only). The toasting `post`/`get` on purpose: a refused or failed
 * read is shown to the admin as the server's message, and the host's interceptor reports HTTP errors to Sentry.
 */
@Injectable({providedIn: 'root'})
export class BackendConfigurationPnNotificationLogService {
  constructor(private apiBaseService: ApiBaseService) {}

  index(model: NotificationLogRequestModel): Observable<OperationDataResult<NotificationLogListModel>> {
    return this.apiBaseService.post(`${NotificationLogMethods.Base}/index`, model);
  }

  summary(model: NotificationLogRequestModel): Observable<OperationDataResult<NotificationLogSummaryModel>> {
    return this.apiBaseService.post(`${NotificationLogMethods.Base}/summary`, model);
  }

  status(): Observable<OperationDataResult<NotificationLogStatusModel>> {
    return this.apiBaseService.get(`${NotificationLogMethods.Base}/status`);
  }

  /** `timeZone` is the browser's IANA zone; the strip's days are local days in it. */
  devices(timeZone: string): Observable<OperationDataResult<NotificationLogDevicesModel>> {
    return this.apiBaseService.get(`${NotificationLogMethods.Base}/devices`, {timeZone});
  }

  filterOptions(): Observable<OperationDataResult<NotificationLogFilterOptionsModel>> {
    return this.apiBaseService.get(`${NotificationLogMethods.Base}/filter-options`);
  }
}
