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
  NotificationSendLogDetailModel,
  NotificationSendLogListModel,
  NotificationSendLogRequestModel,
  NotificationSilentSummaryModel,
} from '../models';

export const NotificationLogMethods = {
  Base: 'api/backend-configuration-pn/notification-log',
};

/**
 * Notification dashboard (admin only, read-only): phase 1 reads the reminder outbox, phase 2 the send log. The toasting `post`/`get` on purpose: a refused or failed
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

  /** Phase 2: one page of the send log (every logged FCM send). */
  sendLog(model: NotificationSendLogRequestModel): Observable<OperationDataResult<NotificationSendLogListModel>> {
    return this.apiBaseService.post(`${NotificationLogMethods.Base}/send-log/index`, model);
  }

  /** One send's failed and pruned devices; accepted devices are a count. */
  sendLogDetail(id: number): Observable<OperationDataResult<NotificationSendLogDetailModel>> {
    return this.apiBaseService.get(`${NotificationLogMethods.Base}/send-log/${id}`);
  }

  /** Daily counts of silent calendar pushes over the request's period (worker filter applies). */
  silentSummary(model: NotificationSendLogRequestModel): Observable<OperationDataResult<NotificationSilentSummaryModel>> {
    return this.apiBaseService.post(`${NotificationLogMethods.Base}/send-log/silent-summary`, model);
  }

  /** Workers that occur in the send log. */
  sendLogFilterOptions(): Observable<OperationDataResult<NotificationLogFilterOptionsModel>> {
    return this.apiBaseService.get(`${NotificationLogMethods.Base}/send-log/filter-options`);
  }
}
