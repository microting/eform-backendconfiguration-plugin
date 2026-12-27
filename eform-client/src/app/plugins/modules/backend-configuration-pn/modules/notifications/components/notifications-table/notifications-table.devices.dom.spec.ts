import {describe, it, expect, beforeEach} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideNoopAnimations} from '@angular/platform-browser/animations';
import {TranslateModule} from '@ngx-translate/core';
import {
  NotificationDispatchKind,
  NotificationDispatchOutcome,
  NotificationLogDispatchModel,
  NotificationLogRowModel,
  NotificationState,
} from '../../../../models';
import {NotificationsTableComponent} from './notifications-table.component';

const send: NotificationLogDispatchModel = {
  id: 7, dispatchedAtUtc: '2026-12-01T11:45:04Z', kind: NotificationDispatchKind.TaskReminder, deviceCount: 2,
  successCount: 1, failureCount: 1, prunedCount: 1, errorCode: 'unregistered',
  outcome: NotificationDispatchOutcome.Partial, unansweredCount: 0,
  failures: [{
    deviceTokenId: 11, platform: 'android', appVersion: '3.16.4', deviceModel: 'SM-A536B', osVersion: 'Android 14',
    errorCode: 'unregistered', pruned: true,
  }],
};

const row = (id: number, patch: Partial<NotificationLogRowModel> = {}): NotificationLogRowModel => ({
  id, title: `Task ${id}`, body: 'Starter kl. 13:00', sdkSiteId: 10 + id, workerName: `Worker ${id}`, propertyId: 1,
  propertyName: 'Lindegården', plannedStartUtc: '2026-12-01T12:00:00Z', sendAtUtc: '2026-12-01T11:45:00Z',
  sentAtUtc: '2026-12-01T11:45:03Z', withdrawnAtUtc: null, state: NotificationState.Sent, attempts: 1, lastError: null,
  createdAtUtc: '2026-11-30T12:00:00Z', updatedAtUtc: '2026-12-01T11:45:03Z',
  kind: NotificationDispatchKind.TaskReminder, dispatches: [], targetDeviceCount: null, ...patch,
});

/** The mockup's columns and expansion: type, device dots, "Firebase answer per device" next to the timeline. */
describe('NotificationsTableComponent (devices and type)', () => {
  let fixture: ComponentFixture<NotificationsTableComponent>;
  const el = () => fixture.nativeElement as HTMLElement;
  const $ = (selector: string) => el().querySelector(selector) as HTMLElement | null;
  const open = (id: number) => {
    $(`#notificationExpand-${id}`)!.dispatchEvent(new MouseEvent('click', {bubbles: true}));
    fixture.detectChanges();
  };

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot(), NotificationsTableComponent],
      providers: [provideNoopAnimations()],
    });
    fixture = TestBed.createComponent(NotificationsTableComponent);
    fixture.componentRef.setInput('rows', [
      row(1, {dispatches: [send]}),
      row(2, {state: NotificationState.Pending, sentAtUtc: null, attempts: 0, targetDeviceCount: 1}),
      row(3, {state: NotificationState.Failed, sentAtUtc: null, attempts: 5, lastError: 'CREDENTIAL_MISSING'}),
      row(4, {state: NotificationState.Pending, sentAtUtc: null, attempts: 0, targetDeviceCount: 0}),
    ]);
    fixture.componentRef.setInput('total', 4);
    fixture.detectChanges();
  });

  it('orders the columns like the mockup, with the type and the devices', () => {
    const headers = Array.from(el().querySelectorAll('th')).map((th) =>
      Array.from(th.classList).find((c) => c.startsWith('mat-column-'))?.replace('mat-column-', ''));
    expect(headers).toEqual(['expand', 'sendAtUtc', 'sentAtUtc', 'kind', 'title', 'workerName', 'propertyName', 'state',
      'attempts', 'devices']);
    const kind = $('#notificationExpand-1')!.closest('tr')!.querySelector('.mat-column-kind')!;
    expect(kind.textContent).toContain('alarm');
    expect(kind.textContent).toContain('Task reminder');
  });

  it('shows the last send\'s dots and count, hollow dots for a waiting reminder, a dash when unknown', () => {
    const sent = $('#notificationDevices-1')!;
    expect(Array.from(sent.querySelectorAll('.sl-dot')).map((d) => d.className)).toEqual([
      'sl-dot sl-dot--ok', 'sl-dot sl-dot--warn']);
    expect(sent.textContent?.trim()).toBe('2');
    expect($('#notificationDevices-2')!.querySelectorAll('.sl-dot--none')).toHaveLength(1);
    expect($('#notificationDevices-3')).toBeNull();
    expect($('#notificationExpand-3')!.closest('tr')!.querySelector('.mat-column-devices')?.textContent?.trim())
      .toBe('–');
  });

  it('puts the error code under the failed status chip', () => {
    const state = $('#notificationExpand-3')!.closest('tr')!.querySelector('.mat-column-state')!;
    expect(state.querySelector('.nt-chip--failed')).not.toBeNull();
    expect(state.querySelector('.nt-code')?.textContent).toBe('CREDENTIAL_MISSING');
  });

  it('opens "Firebase answer per device" next to the timeline, with the send events in the timeline', () => {
    open(1);
    const expansion = $('#notificationTimeline-1')!;
    expect(expansion.classList).toContain('nt-exp-grid');
    const panel = $('#notificationDevicePanel-1')!;
    expect(panel.querySelector('h4')?.textContent).toBe('Firebase answer per device');
    const cards = Array.from(panel.querySelectorAll('.sl-dev'));
    expect(cards).toHaveLength(2);
    expect(cards[0].textContent).toContain('1 device accepted by Firebase');
    expect(cards[0].querySelector('.nt-chip--sent')?.textContent).toContain('Accepted by Firebase');
    expect(cards[1].textContent).toContain('SM-A536B');
    expect(cards[1].textContent).toContain('Invalid token removed');
    expect(cards[1].textContent).toContain('app {{version}}');

    const timeline = Array.from(expansion.querySelectorAll('.nt-tl li'));
    expect(timeline.map((li) => li.className)).toEqual(['', '', '', '', 'nt-tl-warn', '']);
    expect(timeline[4].textContent).toContain('{{device}}: invalid token – removed');
    expect(timeline[4].querySelector('.nt-code')?.textContent).toBe('unregistered');
    expect(el().textContent).not.toMatch(/deliver/i);
  });

  it('shows "Unknown device" in the card and the timeline for a device without model or platform', () => {
    fixture.componentRef.setInput('rows', [row(5, {dispatches: [{...send, failures: [
      {...send.failures[0], deviceModel: '', platform: null}]}]})]);
    fixture.detectChanges();
    open(5);
    expect($('#notificationDevicePanel-5 .sl-dev--warn b')?.textContent).toBe('Unknown device');
    expect($('#notificationTimeline-5 .nt-tl-warn')?.textContent).toContain('{{device}}: invalid token – removed');
    const code = $('#notificationDevicePanel-5 .sl-dev--warn .nt-code');
    expect(code?.textContent).toBe('unregistered');
  });

  it('words one device in the singular and two in the plural, in the panel and the timeline', () => {
    const one = {...send, deviceCount: 1, successCount: 1, failureCount: 0, prunedCount: 0, failures: []};
    fixture.componentRef.setInput('rows', [
      row(6, {dispatches: [one], targetDeviceCount: 1}),
      row(7, {dispatches: [{...one, deviceCount: 2, successCount: 2}]}),
      row(8, {sentAtUtc: null, state: NotificationState.Pending, targetDeviceCount: 1}),
      row(9, {sentAtUtc: null, state: NotificationState.Pending, targetDeviceCount: 2}),
    ]);
    fixture.detectChanges();
    open(6);
    expect($('#notificationDevicePanel-6')!.textContent).toContain('1 device accepted by Firebase');
    expect($('#notificationTimeline-6')!.textContent).toContain('Sent to 1 device');
    expect($('#notificationTimeline-6')!.textContent).toContain('Accepted by Firebase on 1 device');
    open(7);
    expect($('#notificationDevicePanel-7')!.textContent).toContain('{{count}} devices accepted by Firebase');
    expect($('#notificationTimeline-7')!.textContent).toContain('Sent to {{count}} devices');
    open(8);
    expect($('#notificationDevicePanel-8')!.textContent).toContain('Not sent yet – 1 device would get it now.');
    open(9);
    expect($('#notificationDevicePanel-9')!.textContent).toContain('Not sent yet – {{count}} devices would get it now.');
  });

  it('says so, muted and without an error, when no send is logged', () => {
    open(2);
    expect($('#notificationDevicePanel-2 .nt-exp-empty')?.textContent)
      .toContain('Not sent yet – 1 device would get it now.');
    open(3);
    expect($('#notificationDevicePanel-3 .nt-exp-empty')?.textContent)
      .toContain('No per-device answer is logged for this reminder.');
    open(4);
    expect($('#notificationDevicePanel-4 .nt-exp-empty')?.textContent)
      .toContain('Not sent yet – the worker has no device with task reminders on.');
    expect(el().querySelector('.sl-dev')).toBeNull();
  });
});
