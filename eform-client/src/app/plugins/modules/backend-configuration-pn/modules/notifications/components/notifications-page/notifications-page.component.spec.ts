import {describe, it, expect, beforeEach, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {TranslateService} from '@ngx-translate/core';
import {Subject, of, throwError} from 'rxjs';
import {TitleService} from 'src/app/common/services';
import {NotificationState} from '../../../../models';
import {BackendConfigurationPnNotificationLogService} from '../../../../services';
import {NotificationsPageComponent} from './notifications-page.component';

const ok = <T>(model: T) => of({success: true, model});

describe('NotificationsPageComponent', () => {
  let service: Record<'index' | 'summary' | 'status' | 'devices' | 'filterOptions', Mock>;
  let component: NotificationsPageComponent;
  let title: {setTitle: Mock};

  beforeEach(() => {
    vi.useFakeTimers({toFake: ['Date']});
    vi.setSystemTime(new Date('2026-12-09T12:00:00Z'));
    service = {
      index: vi.fn().mockReturnValue(ok({total: 1, rows: [{id: 7}]})),
      summary: vi.fn().mockReturnValue(ok({sentToday: 2, days: []})),
      status: vi.fn().mockReturnValue(ok({firebaseConfigured: false, overduePendingCount: 3, oldestOverdueSendAtUtc: null})),
      devices: vi.fn().mockReturnValue(ok({workers: []})),
      filterOptions: vi.fn().mockReturnValue(ok({workers: [{id: 1, name: 'Mette'}], properties: []})),
    };
    title = {setTitle: vi.fn()};
    TestBed.configureTestingModule({
      providers: [
        {provide: BackendConfigurationPnNotificationLogService, useValue: service},
        {provide: TitleService, useValue: title},
        {provide: TranslateService, useValue: {get: vi.fn((key: string) => of(key === 'Notifications' ? 'Notifikationer' : key))}},
      ],
    });
    component = TestBed.runInInjectionContext(() => new NotificationsPageComponent());
    component.ngOnInit();
  });

  afterEach(() => {
    component.ngOnDestroy();
    vi.useRealTimers();
  });

  it('loads status, options, rows and summary for the last 14 local days; devices only when tab B opens', () => {
    expect(service.status).toHaveBeenCalledTimes(1);
    expect(service.filterOptions).toHaveBeenCalledTimes(1);
    expect(component.rows).toEqual([{id: 7}]);
    expect(component.total).toBe(1);
    expect(component.summary?.sentToday).toBe(2);
    expect(component.status?.firebaseConfigured).toBe(false);
    const request = service.index.mock.calls[0][0];
    expect(request).toMatchObject({
      fromUtc: new Date(2026, 10, 26).toISOString(), toUtc: null, states: [], sort: 'sendAtUtc', isSortDsc: true,
      offset: 0, pageSize: 25, timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
    });
    expect(service.summary.mock.calls[0][0].timeZone).toBe(Intl.DateTimeFormat().resolvedOptions().timeZone);
    expect(service.devices).not.toHaveBeenCalled();

    component.onTabChange(1);
    component.onTabChange(0);
    component.onTabChange(1);
    expect(service.devices).toHaveBeenCalledTimes(1);
    expect(service.devices).toHaveBeenCalledWith(Intl.DateTimeFormat().resolvedOptions().timeZone);
  });

  it('names the browser tab after the page and gives the default title back on leaving', () => {
    expect(title.setTitle).toHaveBeenCalledWith('Notifikationer');
    component.ngOnDestroy();
    expect(title.setTitle).toHaveBeenLastCalledWith('eForm Backend');
  });

  it('turns the filters into a request and starts again on the first page', () => {
    component.onPage({pageIndex: 2, pageSize: 50, length: 500});
    expect(service.index.mock.lastCall![0]).toMatchObject({offset: 100, pageSize: 50});

    component.onFiltersChanged({
      periodDays: 7, sdkSiteIds: [4], stateKeys: ['failed', 'withdrawn'], propertyIds: [9], kinds: [], searchText: '  stald ',
    });
    expect(service.index.mock.lastCall![0]).toMatchObject({
      fromUtc: new Date(2026, 11, 3).toISOString(), sdkSiteIds: [4], propertyIds: [9], searchText: 'stald', offset: 0,
      states: [NotificationState.WithdrawPending, NotificationState.Withdrawing, NotificationState.Withdrawn,
        NotificationState.Failed],
    });
    expect(service.summary).toHaveBeenCalledTimes(2);

    component.onSort({active: 'attempts', direction: 'asc'});
    expect(service.index.mock.lastCall![0]).toMatchObject({sort: 'attempts', isSortDsc: false, offset: 0});
  });

  it('drops the answer of a request a newer one replaced', () => {
    const slow = new Subject<unknown>();
    service.index.mockReturnValueOnce(slow);
    component.onPage({pageIndex: 1, pageSize: 25, length: 100});
    service.index.mockReturnValueOnce(ok({total: 9, rows: [{id: 9}]}));
    component.onPage({pageIndex: 2, pageSize: 25, length: 100});
    slow.next({success: true, model: {total: 1, rows: [{id: 1}]}});

    expect(component.rows).toEqual([{id: 9}]);
  });

  it('drops a stale summary: an older filter\'s answer never overwrites a newer one', () => {
    const slow = new Subject<unknown>();
    service.summary.mockReturnValueOnce(slow);
    component.onFiltersChanged({periodDays: 7, sdkSiteIds: [], stateKeys: [], propertyIds: [], kinds: [], searchText: ''});
    service.summary.mockReturnValueOnce(ok({sentToday: 5, days: []}));
    component.onFiltersChanged({periodDays: 30, sdkSiteIds: [], stateKeys: [], propertyIds: [], kinds: [], searchText: ''});
    slow.next({success: true, model: {sentToday: 1, days: []}});

    expect(component.summary?.sentToday).toBe(5);
  });

  it('keeps loading after an HTTP error', () => {
    const error = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    service.index.mockReturnValueOnce(throwError(() => new Error('down')));
    component.onPage({pageIndex: 1, pageSize: 25, length: 100});
    expect(component.loading).toBe(false);
    service.index.mockReturnValueOnce(ok({total: 2, rows: [{id: 2}]}));
    component.onPage({pageIndex: 0, pageSize: 25, length: 100});

    expect(component.rows).toEqual([{id: 2}]);
    error.mockRestore();
  });

  it('writes a refused or failed read to the console and keeps what it had', () => {
    const error = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    service.summary.mockReturnValueOnce(of({success: false, message: 'nope'}));
    service.status.mockReturnValueOnce(throwError(() => new Error('down')));
    component.refresh();

    expect(component.summary?.sentToday).toBe(2);
    expect(component.status?.firebaseConfigured).toBe(false);
    expect(error).toHaveBeenCalledWith('Notification log: summary was refused', 'nope');
    expect(error).toHaveBeenCalledWith('Notification log: status failed', expect.any(Error));
    error.mockRestore();
  });
});
