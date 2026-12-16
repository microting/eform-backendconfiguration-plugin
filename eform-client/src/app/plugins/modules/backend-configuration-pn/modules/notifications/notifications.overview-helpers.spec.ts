import {describe, it, expect} from 'vitest';
import {
  NotificationDispatchKind,
  NotificationDispatchOutcome,
  NotificationLogDispatchModel,
  NotificationLogRowModel,
  NotificationLogSubjectModel,
  NotificationState,
} from '../../models';
import {
  OVERVIEW_KIND_OPTIONS,
  isTaskReminderRow,
  rowDevices,
  rowKey,
  rowSend,
  rowSubtitle,
  rowTimeline,
  rowTitle,
} from './notifications.helpers';

const send = (patch: Partial<NotificationLogDispatchModel> = {}): NotificationLogDispatchModel => ({
  id: 40, dispatchedAtUtc: '2026-12-09T05:12:00Z', kind: NotificationDispatchKind.TailBiteOutbreak, deviceCount: 1,
  successCount: 1, failureCount: 0, prunedCount: 0, errorCode: null, outcome: NotificationDispatchOutcome.AllAccepted,
  unansweredCount: 0, failures: [], ...patch,
});

const subject = (patch: Partial<NotificationLogSubjectModel>): NotificationLogSubjectModel => ({
  locationPath: null, registeredByName: null, registeredAtUtc: null, planDayKey: null, dueDaysAgo: null, ...patch,
});

/** A send row as the server shapes it: planned and sent at its dispatch time, the send itself as its only dispatch. */
const pushRow = (kind: NotificationDispatchKind, patch: Partial<NotificationLogRowModel> = {}): NotificationLogRowModel => ({
  id: 40, title: 'Udbrud af halebid', body: 'Sti 14: risikovurdering mangler.', sdkSiteId: 3, workerName: 'Søren Brandt',
  propertyId: 1, propertyName: 'Grønhøj', plannedStartUtc: '2026-12-09T05:12:00Z', sendAtUtc: '2026-12-09T05:12:00Z',
  sentAtUtc: '2026-12-09T05:12:00Z', withdrawnAtUtc: null, state: NotificationState.Sent, attempts: 1, lastError: null,
  createdAtUtc: '2026-12-09T05:12:00Z', updatedAtUtc: '2026-12-09T05:12:00Z', kind, subject: null,
  dispatches: [send({kind})], targetDeviceCount: null, ...patch,
});

describe('overview rows of every kind', () => {
  it('offers task reminders and the five visible push kinds as types, with the send log\'s labels', () => {
    expect(OVERVIEW_KIND_OPTIONS).toEqual([
      {kind: NotificationDispatchKind.TaskReminder, label: 'Task reminder'},
      {kind: NotificationDispatchKind.TailBiteOutbreak, label: 'Tail biting'},
      {kind: NotificationDispatchKind.AdhocReminder, label: 'Adhoc reminder'},
      {kind: NotificationDispatchKind.TailBiteDailyReminder, label: 'Tail biting, daily reminder'},
      {kind: NotificationDispatchKind.ChemicalAlert, label: 'Chemical alert'},
      {kind: NotificationDispatchKind.ChemicalAlertSummary, label: 'Chemical alert summary'},
    ]);
  });

  it('keys a reminder by its id and a push by kind and id, so equal ids stay apart', () => {
    const reminder = pushRow(NotificationDispatchKind.TaskReminder, {dispatches: []});
    const adhoc = pushRow(NotificationDispatchKind.AdhocReminder);
    expect(rowKey(reminder)).toBe('40');
    expect(rowKey({id: 40})).toBe('40');
    expect(rowKey(adhoc)).toBe(`${NotificationDispatchKind.AdhocReminder}-40`);
    expect(isTaskReminderRow({})).toBe(true);
    expect(isTaskReminderRow(adhoc)).toBe(false);
  });

  it('shows a push row\'s own send in the panel and the dots, whatever its kind', () => {
    const failed = send({kind: NotificationDispatchKind.ChemicalAlert, deviceCount: 2, successCount: 0, failureCount: 2});
    const row = pushRow(NotificationDispatchKind.ChemicalAlert, {dispatches: [failed]});
    expect(rowSend(row)).toBe(failed);
    expect(rowDevices(row)).toEqual({dots: ['err', 'err'], count: 2});
    expect(rowSend(pushRow(NotificationDispatchKind.ChemicalAlert, {dispatches: []}))).toBeNull();
  });

  it('gives a push row only its send in the timeline', () => {
    const row = pushRow(NotificationDispatchKind.AdhocReminder, {
      dispatches: [send({kind: NotificationDispatchKind.AdhocReminder, deviceCount: 2, successCount: 1, failureCount: 1,
        prunedCount: 1, errorCode: 'unregistered', failures: [{
          deviceTokenId: 1, platform: 'android', appVersion: '3.16.4', deviceModel: 'SM-A536B', osVersion: 'Android 14',
          errorCode: 'unregistered', pruned: true,
        }]})],
    });
    const timeline = rowTimeline(row, new Date('2026-12-09T12:00:00Z'));
    expect(timeline.map((e) => e.label)).toEqual([
      'Sent to {{count}} devices', 'Accepted by Firebase on {{count}} devices', '{{device}}: invalid token – removed',
    ]);
    expect(timeline.map((e) => e.label)).not.toContain('Task starts');
    const noDevice = pushRow(NotificationDispatchKind.AdhocReminder, {
      dispatches: [send({deviceCount: 0, successCount: 0, errorCode: 'no-devices'})],
    });
    expect(rowTimeline(noDevice, new Date())).toEqual([
      {atUtc: '2026-12-09T05:12:00Z', label: 'No device to send to', tone: 'err', code: 'no-devices'},
    ]);
  });

  it('still builds a reminder\'s full timeline', () => {
    const reminder = pushRow(NotificationDispatchKind.TaskReminder, {dispatches: [], plannedStartUtc: '2026-12-09T06:00:00Z'});
    expect(rowTimeline(reminder, new Date('2026-12-09T12:00:00Z')).map((e) => e.label)).toContain('Task starts');
  });
});

describe('titles and subtitles', () => {
  it('names an outbreak alert\'s pen and registrar, with the date when it was another day', () => {
    const row = pushRow(NotificationDispatchKind.TailBiteOutbreak, {
      subject: subject({
        locationPath: 'Stald 3 › Sti 14, sektion B', registeredByName: 'Jonas Lund',
        registeredAtUtc: '2026-12-09T05:12:00Z',
      }),
    });
    expect(rowTitle(row)).toEqual({key: 'Tail biting in {{location}}', params: {location: 'Stald 3 › Sti 14, sektion B'}});
    const local = new Date('2026-12-09T05:12:00Z');
    const hhmm = `${String(local.getHours()).padStart(2, '0')}:${String(local.getMinutes()).padStart(2, '0')}`;
    expect(rowSubtitle(row)).toEqual({key: 'Registered by {{name}} at {{time}}', params: {name: 'Jonas Lund', time: hhmm}});

    const earlier = pushRow(NotificationDispatchKind.TailBiteOutbreak, {
      subject: subject({locationPath: 'Sti 2', registeredByName: 'Jonas Lund', registeredAtUtc: '2026-12-06T12:00:00Z'}),
    });
    expect(rowSubtitle(earlier)?.params?.['time']).toMatch(/^06\.12\.2026 \d\d:\d\d$/);
  });

  it('falls back to the stored title and body when the outbreak or its parts are gone', () => {
    const gone = pushRow(NotificationDispatchKind.TailBiteOutbreak);
    expect(rowTitle(gone)).toEqual({text: 'Udbrud af halebid'});
    expect(rowSubtitle(gone)).toEqual({text: 'Sti 14: risikovurdering mangler.'});
    const noPen = pushRow(NotificationDispatchKind.TailBiteOutbreak, {subject: subject({registeredByName: 'Jonas Lund'})});
    expect(rowTitle(noPen)).toEqual({text: 'Udbrud af halebid'});
    expect(rowSubtitle(noPen), 'a name without a time is not enough')
      .toEqual({text: 'Sti 14: risikovurdering mangler.'});
  });

  it('says when an adhoc reminder was due: today, yesterday or its date; else its stored body', () => {
    const adhoc = (dueDaysAgo: number | null, planDayKey: string | null) => pushRow(NotificationDispatchKind.AdhocReminder, {
      title: 'Kontrol af nødbelysning', body: 'Påmindelse: Opgaven har deadline 08-12-2026',
      subject: planDayKey ? subject({planDayKey, dueDaysAgo}) : null,
    });
    expect(rowTitle(adhoc(0, '2026-12-09'))).toEqual({text: 'Kontrol af nødbelysning'});
    expect(rowSubtitle(adhoc(0, '2026-12-09'))).toEqual({key: 'Reminder: due today'});
    expect(rowSubtitle(adhoc(1, '2026-12-08'))).toEqual({key: 'Reminder: due yesterday'});
    expect(rowSubtitle(adhoc(8, '2026-12-01'))).toEqual({key: 'Reminder: due {{date}}', params: {date: '01.12.2026'}});
    expect(rowSubtitle(adhoc(-2, '2026-12-11'))).toEqual({key: 'Reminder: due {{date}}', params: {date: '11.12.2026'}});
    expect(rowSubtitle(adhoc(null, null))).toEqual({text: 'Påmindelse: Opgaven har deadline 08-12-2026'});
  });

  it('shows the stored text of daily, chemical and reminder rows, and the kind when a push stored no title', () => {
    for (const kind of [NotificationDispatchKind.TailBiteDailyReminder, NotificationDispatchKind.ChemicalAlert,
      NotificationDispatchKind.ChemicalAlertSummary, NotificationDispatchKind.TaskReminder]) {
      const row = pushRow(kind, {title: 'Stored title', body: 'Stored body'});
      expect(rowTitle(row)).toEqual({text: 'Stored title'});
      expect(rowSubtitle(row)).toEqual({text: 'Stored body'});
    }
    const bare = pushRow(NotificationDispatchKind.ChemicalAlertSummary, {title: null as unknown as string, body: ''});
    expect(rowTitle(bare)).toEqual({key: 'Chemical alert summary'});
    expect(rowSubtitle(bare)).toBeNull();
  });
});
