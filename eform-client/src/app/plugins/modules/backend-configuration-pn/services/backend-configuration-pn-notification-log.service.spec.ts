import {describe, it, expect, beforeEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {of} from 'rxjs';
import {BackendConfigurationPnNotificationLogService} from './backend-configuration-pn-notification-log.service';
import {
  NotificationDispatchKind,
  NotificationDispatchOutcome,
  NotificationLogRequestModel,
  NotificationSendLogRequestModel,
  NotificationState,
} from '../models';

/** Pins the routes and verbs of the notification dashboard's admin-only reads (phase 1 and the phase-2 send log). */
describe('BackendConfigurationPnNotificationLogService', () => {
  let service: BackendConfigurationPnNotificationLogService;
  let api: {post: Mock; get: Mock};

  const request: NotificationLogRequestModel = {
    fromUtc: '2026-11-26T00:00:00.000Z', toUtc: null, sdkSiteIds: [3], states: [NotificationState.Failed],
    propertyIds: [], searchText: 'stald', sort: 'sendAtUtc', isSortDsc: true, offset: 0, pageSize: 25,
    timeZone: 'Europe/Copenhagen',
  };

  beforeEach(() => {
    api = {post: vi.fn().mockReturnValue(of({success: true})), get: vi.fn().mockReturnValue(of({success: true}))};
    service = new BackendConfigurationPnNotificationLogService(api as any);
  });

  it('index and summary post the filter', () => {
    service.index(request).subscribe();
    service.summary(request).subscribe();

    expect(api.post).toHaveBeenCalledWith('api/backend-configuration-pn/notification-log/index', request);
    expect(api.post).toHaveBeenCalledWith('api/backend-configuration-pn/notification-log/summary', request);
  });

  it('status, devices and filter options are GETs', () => {
    service.status().subscribe();
    service.devices('Europe/Copenhagen').subscribe();
    service.filterOptions().subscribe();

    expect(api.get.mock.calls).toEqual([
      ['api/backend-configuration-pn/notification-log/status'],
      ['api/backend-configuration-pn/notification-log/devices', {timeZone: 'Europe/Copenhagen'}],
      ['api/backend-configuration-pn/notification-log/filter-options'],
    ]);
  });

  describe('send log (phase 2)', () => {
    const sendLogRequest: NotificationSendLogRequestModel = {
      fromUtc: '2026-11-26T00:00:00.000Z', toUtc: null, sdkSiteIds: [3], kinds: [NotificationDispatchKind.TaskReminder],
      outcomes: [NotificationDispatchOutcome.Partial], sort: 'dispatchedAtUtc', isSortDsc: true, offset: 0, pageSize: 25,
      timeZone: 'Europe/Copenhagen',
    };

    it('index and the silent summary post the filter', () => {
      service.sendLog(sendLogRequest).subscribe();
      service.silentSummary(sendLogRequest).subscribe();

      expect(api.post.mock.calls).toEqual([
        ['api/backend-configuration-pn/notification-log/send-log/index', sendLogRequest],
        ['api/backend-configuration-pn/notification-log/send-log/silent-summary', sendLogRequest],
      ]);
    });

    it('a send\'s devices and the filter options are GETs', () => {
      service.sendLogDetail(42).subscribe();
      service.sendLogFilterOptions().subscribe();

      expect(api.get.mock.calls).toEqual([
        ['api/backend-configuration-pn/notification-log/send-log/42'],
        ['api/backend-configuration-pn/notification-log/send-log/filter-options'],
      ]);
    });
  });
});
