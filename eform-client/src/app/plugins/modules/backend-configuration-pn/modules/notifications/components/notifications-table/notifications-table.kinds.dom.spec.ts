import {describe, it, expect, beforeEach} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideNoopAnimations} from '@angular/platform-browser/animations';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {
  NotificationDispatchKind,
  NotificationDispatchOutcome,
  NotificationLogDispatchModel,
  NotificationLogRowModel,
  NotificationState,
} from '../../../../models';
import {NotificationsTableComponent} from './notifications-table.component';

const send = (kind: NotificationDispatchKind, patch: Partial<NotificationLogDispatchModel> = {}): NotificationLogDispatchModel => ({
  id: 7, dispatchedAtUtc: '2026-12-09T05:12:00Z', kind, deviceCount: 1, successCount: 1, failureCount: 0,
  prunedCount: 0, errorCode: null, outcome: NotificationDispatchOutcome.AllAccepted, unansweredCount: 0, failures: [],
  ...patch,
});

/** A row as the server shapes it; a push row carries its own send. */
const row = (kind: NotificationDispatchKind, id: number, patch: Partial<NotificationLogRowModel> = {}): NotificationLogRowModel => ({
  id, title: `Title ${id}`, body: `Body ${id}`, sdkSiteId: 3, workerName: 'Søren Brandt', propertyId: 1,
  propertyName: 'Grønhøj', plannedStartUtc: '2026-12-09T05:12:00Z', sendAtUtc: '2026-12-09T05:12:00Z',
  sentAtUtc: '2026-12-09T05:12:00Z', withdrawnAtUtc: null, state: NotificationState.Sent, attempts: 1, lastError: null,
  createdAtUtc: '2026-12-09T05:12:00Z', updatedAtUtc: '2026-12-09T05:12:00Z', kind, subject: null,
  dispatches: kind === NotificationDispatchKind.TaskReminder ? [] : [send(kind, {id})], targetDeviceCount: null,
  ...patch,
});

const outbreak = row(NotificationDispatchKind.TailBiteOutbreak, 7, {
  title: 'Udbrud af halebid',
  subject: {
    locationPath: 'Stald 3 › Sti 14, sektion B', registeredByName: 'Jonas Lund', registeredAtUtc: '2026-12-09T05:12:00Z',
    planDayKey: null, dueDaysAgo: null,
  },
});
const adhoc = row(NotificationDispatchKind.AdhocReminder, 8, {
  title: 'Kontrol af nødbelysning', state: NotificationState.Failed, lastError: 'CREDENTIAL_MISSING',
  subject: {locationPath: null, registeredByName: null, registeredAtUtc: null, planDayKey: '2026-12-08', dueDaysAgo: 1},
  dispatches: [send(NotificationDispatchKind.AdhocReminder, {
    id: 8, deviceCount: 2, successCount: 0, failureCount: 2, prunedCount: 1, errorCode: 'CREDENTIAL_MISSING',
    outcome: NotificationDispatchOutcome.AllFailed, unansweredCount: 1, failures: [{
      deviceTokenId: 11, platform: 'android', appVersion: '3.16.4', deviceModel: 'SM-A536B', osVersion: 'Android 14',
      errorCode: 'unregistered', pruned: true,
    }],
  })],
});

/** The mockup's mixed rows: a type icon per kind, built titles and subtitles, and a push's own send when opened. */
describe('NotificationsTableComponent (rows of every kind)', () => {
  let fixture: ComponentFixture<NotificationsTableComponent>;
  const el = () => fixture.nativeElement as HTMLElement;
  const $ = (selector: string) => el().querySelector(selector) as HTMLElement | null;
  const cell = (key: string, column: string) =>
    $(`#notificationExpand-${key}`)!.closest('tr')!.querySelector(`.mat-column-${column}`) as HTMLElement;
  const open = (key: string) => {
    $(`#notificationExpand-${key}`)!.dispatchEvent(new MouseEvent('click', {bubbles: true}));
    fixture.detectChanges();
  };

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot(), NotificationsTableComponent],
      providers: [provideNoopAnimations()],
    });
    // Only the built messages are translated (as in enUS), so their parameters are filled in; every other key shows as is.
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('en', {
      'Tail biting in {{location}}': 'Tail biting in {{location}}',
      'Registered by {{name}} at {{time}}': 'Registered by {{name}} at {{time}}',
      'Reminder: due yesterday': 'Reminder: due yesterday',
    });
    translate.use('en');
    fixture = TestBed.createComponent(NotificationsTableComponent);
    fixture.componentRef.setInput('rows', [
      row(NotificationDispatchKind.TaskReminder, 7, {title: 'Vask foderkrybber, stald 3', body: 'Starter kl. 07:00'}),
      outbreak,
      adhoc,
      row(NotificationDispatchKind.TailBiteDailyReminder, 9, {title: 'Opfølgning på halebid', body: 'Tjek rodemateriale'}),
      row(NotificationDispatchKind.ChemicalAlert, 10),
      row(NotificationDispatchKind.ChemicalAlertSummary, 11),
    ]);
    fixture.componentRef.setInput('total', 6);
    fixture.detectChanges();
  });

  it('gives every kind its icon and label in the type column', () => {
    const kinds: [string, string, string][] = [
      ['7', 'alarm', 'Task reminder'],
      [`${NotificationDispatchKind.TailBiteOutbreak}-7`, 'pets', 'Tail biting'],
      [`${NotificationDispatchKind.AdhocReminder}-8`, 'bolt', 'Adhoc reminder'],
      [`${NotificationDispatchKind.TailBiteDailyReminder}-9`, 'pets', 'Tail biting, daily reminder'],
      [`${NotificationDispatchKind.ChemicalAlert}-10`, 'science', 'Chemical alert'],
      [`${NotificationDispatchKind.ChemicalAlertSummary}-11`, 'science', 'Chemical alert summary'],
    ];
    for (const [key, icon, label] of kinds) {
      const type = cell(key, 'kind');
      expect(type.querySelector('mat-icon')?.textContent).toBe(icon);
      expect(type.textContent).toContain(label);
    }
  });

  it('keeps a reminder and a push with the same id apart', () => {
    expect(el().querySelectorAll('#notificationExpand-7')).toHaveLength(1);
    expect(el().querySelectorAll(`#notificationExpand-${NotificationDispatchKind.TailBiteOutbreak}-7`)).toHaveLength(1);
    expect($('#notificationState-7')).not.toBeNull();
    expect($(`#notificationState-${NotificationDispatchKind.TailBiteOutbreak}-7`)).not.toBeNull();
  });

  it('builds the message of an outbreak alert and an adhoc reminder, and shows stored text otherwise', () => {
    const title = (key: string) => cell(key, 'title').querySelector('.nt-title')?.textContent?.trim();
    const body = (key: string) => cell(key, 'title').querySelector('.nt-body')?.textContent?.trim();
    expect(title(`${NotificationDispatchKind.TailBiteOutbreak}-7`)).toBe('Tail biting in Stald 3 › Sti 14, sektion B');
    expect(body(`${NotificationDispatchKind.TailBiteOutbreak}-7`)).toMatch(/^Registered by Jonas Lund at \d\d:\d\d$/);
    expect(title(`${NotificationDispatchKind.AdhocReminder}-8`)).toBe('Kontrol af nødbelysning');
    expect(body(`${NotificationDispatchKind.AdhocReminder}-8`)).toBe('Reminder: due yesterday');
    expect(title(`${NotificationDispatchKind.TailBiteDailyReminder}-9`)).toBe('Opfølgning på halebid');
    expect(body(`${NotificationDispatchKind.TailBiteDailyReminder}-9`)).toBe('Tjek rodemateriale');
    expect(title('7')).toBe('Vask foderkrybber, stald 3');
    expect(body('7')).toBe('Starter kl. 07:00');
  });

  it('shows a failed push with its error code and its own device dots', () => {
    const state = cell(`${NotificationDispatchKind.AdhocReminder}-8`, 'state');
    expect(state.querySelector('.nt-chip--failed')).not.toBeNull();
    expect(state.querySelector('.nt-code')?.textContent).toBe('CREDENTIAL_MISSING');
    const dots = $(`#notificationDevices-${NotificationDispatchKind.AdhocReminder}-8`)!;
    expect(Array.from(dots.querySelectorAll('.sl-dot')).map((d) => d.className)).toEqual([
      'sl-dot sl-dot--err', 'sl-dot sl-dot--warn']);
    const ok = cell(`${NotificationDispatchKind.TailBiteOutbreak}-7`, 'state');
    expect(ok.querySelector('.nt-chip--sent')?.textContent).toContain('Accepted by Firebase');
  });

  it('opens a push on its device panel and a timeline of its send only', () => {
    const key = `${NotificationDispatchKind.AdhocReminder}-8`;
    open(key);
    const panel = $(`#notificationDevicePanel-${key}`)!;
    const cards = Array.from(panel.querySelectorAll('app-notification-device-answers .sl-dev'));
    expect(cards.map((c) => c.className)).toEqual(['sl-dev sl-dev--warn', 'sl-dev sl-dev--err']);
    expect(cards[0].textContent).toContain('SM-A536B');
    expect(cards[1].textContent).toContain('{{count}} devices failed without an answer per device');

    const timeline = Array.from($(`#notificationTimeline-${key}`)!.querySelectorAll('.nt-tl li'));
    expect(timeline.map((li) => li.querySelector('.nt-what')?.textContent?.trim().split(/\s+/)[0])).toEqual([
      'Sent', '{{device}}:', '{{count}}']);
    expect(timeline.map((li) => li.className)).toEqual(['', 'nt-tl-warn', 'nt-tl-err']);
    expect($(`#notificationTimeline-${key}`)!.textContent).not.toContain('Task starts');
    expect(el().textContent).not.toMatch(/deliver/i);
  });

  it('caches each row\'s timeline by kind and id, so the reminder and the push with id 7 differ', () => {
    open('7');
    open(`${NotificationDispatchKind.TailBiteOutbreak}-7`);
    const reminder = Array.from($('#notificationTimeline-7')!.querySelectorAll('.nt-tl li'));
    const push = Array.from($(`#notificationTimeline-${NotificationDispatchKind.TailBiteOutbreak}-7`)!
      .querySelectorAll('.nt-tl li'));
    expect(reminder.some((li) => li.textContent?.includes('Task starts'))).toBe(true);
    expect(push.map((li) => li.querySelector('.nt-what')?.textContent?.trim())).toEqual([
      'Sent to {{count}} devices', 'Accepted by Firebase on {{count}} devices']);
  });
});
