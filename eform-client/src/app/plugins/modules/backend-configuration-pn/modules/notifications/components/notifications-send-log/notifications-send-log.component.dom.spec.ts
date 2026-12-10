import {describe, it, expect, beforeEach, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideNoopAnimations} from '@angular/platform-browser/animations';
import {TranslateModule} from '@ngx-translate/core';
import {of, throwError} from 'rxjs';
import {
  NotificationDispatchKind,
  NotificationDispatchOutcome,
  NotificationSendLogDetailModel,
  NotificationSendLogRowModel,
} from '../../../../models';
import {BackendConfigurationPnNotificationLogService} from '../../../../services';
import {NotificationsSendLogComponent} from './notifications-send-log.component';

const ok = <T>(model: T) => of({success: true, model});

const row = (id: number, patch: Partial<NotificationSendLogRowModel> = {}): NotificationSendLogRowModel => ({
  id,
  dispatchedAtUtc: '2026-12-09T05:45:02Z',
  kind: NotificationDispatchKind.TaskReminder,
  appId: 'eform',
  sdkSiteId: 10 + id,
  workerName: `Worker ${id}`,
  propertyId: 1,
  propertyName: 'Grønhøj',
  plannedStartUtc: '2026-12-09T06:00:00Z',
  taskNotificationId: 100 + id,
  title: `Task ${id}`,
  deviceCount: 3,
  successCount: 1,
  failureCount: 2,
  prunedCount: 1,
  errorCode: 'unregistered',
  outcome: NotificationDispatchOutcome.Partial,
  ...patch,
});

const detail: NotificationSendLogDetailModel = {
  unansweredCount: 0,
  failures: [
    {deviceTokenId: 11, platform: 'android', appVersion: '3.16.4', deviceModel: 'SM-A536B', osVersion: 'Android 14',
      errorCode: 'unregistered', pruned: true},
    {deviceTokenId: 12, platform: 'ios', appVersion: '3.18.2', deviceModel: 'iPhone 13 mini', osVersion: '17.6',
      errorCode: 'quota-exceeded', pruned: false},
  ],
};

/** The "Send log" tab: table with the overview's expansion pattern, device lines on open, silent strip, empty state. */
describe('NotificationsSendLogComponent (DOM)', () => {
  let fixture: ComponentFixture<NotificationsSendLogComponent>;
  let service: Record<'sendLog' | 'sendLogDetail' | 'silentSummary' | 'sendLogFilterOptions', Mock>;
  const el = () => fixture.nativeElement as HTMLElement;
  const $ = (selector: string) => el().querySelector(selector) as HTMLElement | null;
  const click = (target: Element) => {
    target.dispatchEvent(new MouseEvent('click', {bubbles: true}));
    fixture.detectChanges();
  };

  function create(rows: NotificationSendLogRowModel[]) {
    service.sendLog.mockReturnValue(ok({total: rows.length, rows}));
    fixture = TestBed.createComponent(NotificationsSendLogComponent);
    fixture.detectChanges();
  }

  beforeEach(() => {
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    service = {
      sendLog: vi.fn(),
      sendLogDetail: vi.fn().mockReturnValue(ok(detail)),
      silentSummary: vi.fn().mockReturnValue(ok({
        dispatches: 7, devices: 8, accepted: 6, failed: 1, pruned: 0,
        days: [
          {day: '2026-12-08', dispatches: 0, accepted: 0, failed: 0},
          {day: '2026-12-09', dispatches: 7, accepted: 6, failed: 1},
        ],
      })),
      sendLogFilterOptions: vi.fn().mockReturnValue(ok({workers: [{id: 11, name: 'Worker 1'}], properties: []})),
    };
    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot(), NotificationsSendLogComponent],
      providers: [provideNoopAnimations(), {provide: BackendConfigurationPnNotificationLogService, useValue: service}],
    });
  });

  afterEach(() => vi.restoreAllMocks());

  it('loads the last 14 local days, newest first, with the browser zone', () => {
    create([row(1)]);

    const request = service.sendLog.mock.calls[0][0];
    expect(request).toMatchObject({
      toUtc: null, kinds: [], outcomes: [], sort: 'dispatchedAtUtc', isSortDsc: true, offset: 0, pageSize: 25,
      timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
    });
    expect(service.sendLogFilterOptions).toHaveBeenCalledTimes(1);
    expect(service.silentSummary).not.toHaveBeenCalled();
    expect($('#sendLogResultCount')?.textContent).toContain('{{count}} sends');
  });

  it('shows kind, title or a dash, the device counts and the outcome chip', () => {
    create([row(1), row(2, {title: null, deviceCount: 0, successCount: 0, failureCount: 0, prunedCount: 0,
      errorCode: null, outcome: NotificationDispatchOutcome.NoDevices})]);

    const first = $('#sendLogExpand-1')!.closest('tr')!;
    expect(first.querySelector('.mat-column-kind')?.textContent).toContain('Task reminder');
    expect(first.querySelector('.mat-column-title')?.textContent?.trim()).toBe('Task 1');
    expect(first.querySelectorAll('.sl-dot')).toHaveLength(3);
    expect(first.querySelector('.sl-dot--ok')).not.toBeNull();
    expect(first.querySelector('.sl-dot--err')).not.toBeNull();
    expect(first.querySelector('.sl-dot--warn')).not.toBeNull();
    expect($('#sendLogOutcome-1')?.textContent).toContain('Partly failed');
    expect($('#sendLogOutcome-1')?.classList).toContain('nt-chip--expired');

    const second = $('#sendLogExpand-2')!.closest('tr')!;
    expect(second.querySelector('.mat-column-title')?.textContent?.trim()).toBe('—');
    expect($('#sendLogOutcome-2')?.textContent).toContain('No device');
    expect(el().textContent).not.toMatch(/deliver/i);
  });

  it('opens "Firebase answer per device" with the accepted count and one line per failed or pruned device', () => {
    create([row(1)]);
    const toggle = $('#sendLogExpand-1') as HTMLButtonElement;
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect($('#sendLogDevices-1')).toBeNull();

    click(toggle);

    expect(service.sendLogDetail).toHaveBeenCalledWith(1);
    const panel = $('#sendLogDevices-1')!;
    expect(panel.textContent).toContain('Firebase answer per device');
    expect(el().textContent).not.toMatch(/deliver/i);
    const lines = Array.from(panel.querySelectorAll('.sl-dev'));
    expect(lines).toHaveLength(3);
    expect(lines[0].textContent).toContain('{{count}} devices accepted by Firebase');
    expect(lines[1].textContent).toContain('SM-A536B');
    expect(lines[1].textContent).toContain('Invalid token removed');
    expect(lines[1].textContent).toContain('unregistered');
    expect(lines[2].textContent).toContain('iPhone 13 mini');
    expect(lines[2].querySelector('.nt-chip--failed')?.textContent).toContain('Failed');
    expect(lines[2].textContent).toContain('quota-exceeded');
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(toggle.textContent?.trim()).toBe('expand_less');

    click(toggle);
    expect($('#sendLogDevices-1')).toBeNull();
    click(toggle);
    expect(service.sendLogDetail).toHaveBeenCalledTimes(1);
  });

  it('opens a row when the row itself is clicked, and says so when a send had no device', () => {
    create([row(2, {deviceCount: 0, successCount: 0, failureCount: 0, prunedCount: 0,
      outcome: NotificationDispatchOutcome.NoDevices})]);

    click($('#sendLogExpand-2')!.closest('tr')!.querySelector('.mat-column-workerName')!);

    expect($('#sendLogDevices-2')?.textContent).toContain('The worker had no device to send to.');
    expect(service.sendLogDetail).toHaveBeenCalledWith(2);
  });

  it('shows a message when the devices cannot be loaded', () => {
    service.sendLogDetail.mockReturnValue(throwError(() => new Error('500')));
    create([row(1)]);

    click($('#sendLogExpand-1')!);

    expect($('#sendLogDevices-1')?.textContent).toContain('Could not load the devices.');
    expect(console.error).toHaveBeenCalled();
  });

  it('hides silent pushes by default and shows the daily strip when the toggle is on', () => {
    create([row(1)]);
    expect($('#sendLogSilent')).toBeNull();

    click($('#sendLogShowSilent button[role="switch"]')!);

    expect(service.silentSummary).toHaveBeenCalledTimes(1);
    expect($('#sendLogSilent')).not.toBeNull();
    expect($('#sendLogSilentTotals')?.textContent).toContain('silent pushes');
    expect(el().querySelectorAll('.sl-bar')).toHaveLength(2);
    expect(el().querySelectorAll('.sl-bar--err')).toHaveLength(1);

    click($('#sendLogShowSilent button[role="switch"]')!);
    expect($('#sendLogSilent')).toBeNull();
  });

  it('groups a 365-day period into weekly bars, so the strip fits a phone', () => {
    const days = Array.from({length: 365}, (_, i) => ({
      day: new Date(Date.UTC(2025, 11, 10 + i)).toISOString().slice(0, 10), dispatches: i % 3, accepted: i % 3,
      failed: i === 364 ? 1 : 0,
    }));
    service.silentSummary.mockReturnValue(ok({dispatches: 364, devices: 364, accepted: 363, failed: 1, pruned: 0, days}));
    create([row(1)]);

    click($('#sendLogShowSilent button[role="switch"]')!);

    const bars = el().querySelectorAll('.sl-bar');
    expect(bars).toHaveLength(53);
    expect(el().querySelectorAll('.sl-bar--err')).toHaveLength(1);
    expect(el().querySelector('.sl-strip-axis')?.textContent).toContain('One bar = one week');
  });

  it('shows the empty state when the period has no sends', () => {
    create([]);

    expect($('.mtx-grid-no-result')?.textContent).toContain('No sends in this period');
  });
});
