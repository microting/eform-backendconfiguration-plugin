import {formatDate} from '@angular/common';
import {
  NotificationDispatchKind,
  NotificationDispatchOutcome,
  NotificationLogDayModel,
  NotificationLogDispatchModel,
  NotificationLogRowModel,
  NotificationSendLogFailureModel,
  NotificationSendLogRowModel,
  NotificationSilentDayModel,
  NotificationLogWorkerDayModel,
  NotificationLogWorkerModel,
  NotificationState,
} from '../../models';

/**
 * Pure helpers of the notification dashboard (phase 1). Times on the wire are UTC ISO strings; a "day" is a local date
 * in the browser's zone, which every request names, so the server buckets by the same days the admin sees. The
 * templates format times in local time with the date pipe. Every label is an i18n key (English text).
 */

/** The task-reminder outbox keeps rows 30 days, so a longer period would only ever show the same rows. */
export const PERIOD_OPTIONS: {days: number; label: string}[] = [
  {days: 7, label: 'Last 7 days'},
  {days: 14, label: 'Last 14 days'},
  {days: 30, label: 'Last 30 days'},
];

export const DEFAULT_PERIOD_DAYS = 14;
export const DEFAULT_PAGE_SIZE = 25;

/** Local midnight `days - 1` days before today, as a UTC ISO string: the period holds `days` local days with today. */
export function periodStartUtc(days: number, now: Date): string {
  return new Date(now.getFullYear(), now.getMonth(), now.getDate() - (days - 1)).toISOString();
}

/** The browser's IANA zone (e.g. Europe/Copenhagen); the server falls back to Europe/Copenhagen when it is empty. */
export function browserTimeZone(): string {
  return Intl.DateTimeFormat().resolvedOptions().timeZone ?? '';
}

export type ChipTone = 'planned' | 'sending' | 'sent' | 'withdrawn' | 'cancelled' | 'expired' | 'failed';

export interface StateMeta {
  label: string;
  icon: string;
  tone: ChipTone;
}

/** Chip text, icon and colour per state. "Accepted by Firebase", never "Delivered": the outbox cannot know that. */
export const STATE_META: Record<NotificationState, StateMeta> = {
  [NotificationState.Pending]: {label: 'Waiting to be sent', icon: 'schedule', tone: 'planned'},
  [NotificationState.Sending]: {label: 'Sending', icon: 'send', tone: 'sending'},
  [NotificationState.Sent]: {label: 'Accepted by Firebase', icon: 'check', tone: 'sent'},
  [NotificationState.WithdrawPending]: {label: 'Being withdrawn', icon: 'undo', tone: 'withdrawn'},
  [NotificationState.Withdrawing]: {label: 'Being withdrawn', icon: 'undo', tone: 'withdrawn'},
  [NotificationState.Withdrawn]: {label: 'Withdrawn', icon: 'undo', tone: 'withdrawn'},
  [NotificationState.Cancelled]: {label: 'Cancelled', icon: 'block', tone: 'cancelled'},
  [NotificationState.Expired]: {label: 'Expired', icon: 'hourglass_empty', tone: 'expired'},
  [NotificationState.Failed]: {label: 'Failed', icon: 'error', tone: 'failed'},
};

export function stateMeta(state: NotificationState): StateMeta {
  return STATE_META[state] ?? {label: String(state), icon: 'help', tone: 'cancelled'};
}

export interface StateFilterOption {
  key: string;
  label: string;
  states: NotificationState[];
}

/** The status filter: one option per chip text, so the two "being withdrawn" states are one choice. */
export const STATE_FILTER_OPTIONS: StateFilterOption[] = [
  {key: 'pending', label: 'Waiting to be sent', states: [NotificationState.Pending]},
  {key: 'sending', label: 'Sending', states: [NotificationState.Sending]},
  {key: 'sent', label: 'Accepted by Firebase', states: [NotificationState.Sent]},
  {
    key: 'withdrawn', label: 'Withdrawn',
    states: [NotificationState.WithdrawPending, NotificationState.Withdrawing, NotificationState.Withdrawn],
  },
  {key: 'cancelled', label: 'Cancelled', states: [NotificationState.Cancelled]},
  {key: 'expired', label: 'Expired', states: [NotificationState.Expired]},
  {key: 'failed', label: 'Failed', states: [NotificationState.Failed]},
];

export function statesOf(keys: string[]): NotificationState[] {
  return STATE_FILTER_OPTIONS.filter((o) => keys.includes(o.key)).flatMap((o) => o.states);
}

export type TimelineTone = '' | 'err' | 'warn' | 'future';

export interface TimelineEntry {
  atUtc: string;
  label: string;
  params?: Record<string, string | number>;
  tone: TimelineTone;
  code?: string | null;
}

/** The reminder's last logged send (not its withdraw): the one the device panel and the row's dots show. */
export function reminderSend(row: NotificationLogRowModel): NotificationLogDispatchModel | null {
  const sends = (row.dispatches ?? []).filter((d) => d.kind === NotificationDispatchKind.TaskReminder);
  return sends.length ? sends[sends.length - 1] : null;
}

/**
 * A device line's name: the model, else the platform (empty strings skipped); null when neither is known, for the
 * caller's translated "Unknown device". The one rule for the device cards and the timeline.
 */
export function deviceName(failure: NotificationSendLogFailureModel): string | null {
  return failure.deviceModel || failure.platform || null;
}

/**
 * Singular wording of the device-count keys (one separate key per language entry, like the other singular/plural key
 * pairs). Every key here has "{{count}} devices" in its plural form and "1 device" in its singular one.
 */
const SINGULAR_DEVICE_KEYS: Record<string, string> = {
  'Sent to {{count}} devices': 'Sent to 1 device',
  'Withdraw sent to {{count}} devices': 'Withdraw sent to 1 device',
  'Accepted by Firebase on {{count}} devices': 'Accepted by Firebase on 1 device',
  '{{count}} devices accepted by Firebase': '1 device accepted by Firebase',
  '{{count}} devices failed without an answer per device': '1 device failed without an answer per device',
  '{{count}} devices not tried': '1 device not tried',
  'Not sent yet – {{count}} devices would get it now.': 'Not sent yet – 1 device would get it now.',
};

/** The i18n key for a device count: the singular key when count is 1, else the given plural key. */
export function deviceCountKey(pluralKey: string, count: number | null | undefined): string {
  return count === 1 ? (SINGULAR_DEVICE_KEYS[pluralKey] ?? pluralKey) : pluralKey;
}

/** The code the send log stores for a device that was pruned without failing first (no Firebase error to show). */
export const PRUNED_ONLY_ERROR_CODE = 'pruned';

/**
 * One logged send as timeline entries, all at its time and in this order: sent to n devices, accepted by n, then one
 * entry per failed (red) or pruned (amber) device and the failures without a device answer. `unknownDevice` names a
 * device without model and platform (the caller's translated "Unknown device").
 */
export function dispatchTimeline(send: NotificationLogDispatchModel, unknownDevice = 'Unknown device'): TimelineEntry[] {
  const at = send.dispatchedAtUtc;
  const withdraw = send.kind === NotificationDispatchKind.TaskReminderWithdraw;
  if (send.deviceCount <= 0) {
    return [{atUtc: at, label: 'No device to send to', tone: 'err', code: send.errorCode}];
  }
  const entries: TimelineEntry[] = [{
    atUtc: at,
    label: deviceCountKey(withdraw ? 'Withdraw sent to {{count}} devices' : 'Sent to {{count}} devices', send.deviceCount),
    params: {count: send.deviceCount}, tone: '',
  }];
  if (send.successCount > 0) {
    entries.push({
      atUtc: at, label: deviceCountKey('Accepted by Firebase on {{count}} devices', send.successCount),
      params: {count: send.successCount}, tone: '',
    });
  }
  for (const f of send.failures) {
    const code = f.errorCode === PRUNED_ONLY_ERROR_CODE ? null : f.errorCode;
    const params = {device: deviceName(f) ?? unknownDevice};
    entries.push(f.pruned
      ? {atUtc: at, label: '{{device}}: invalid token – removed', params, tone: 'warn', code}
      : {atUtc: at, label: '{{device}}: rejected by Firebase', params, tone: 'err', code});
  }
  if (send.unansweredCount > 0) {
    entries.push({
      atUtc: at,
      label: deviceCountKey('{{count}} devices failed without an answer per device', send.unansweredCount),
      params: {count: send.unansweredCount}, tone: 'err', code: send.errorCode,
    });
  }
  return entries;
}

/**
 * The row's life from its own timestamps: created, due, accepted / withdrawn, how it ended, and the task's start, plus
 * what each logged send got from Firebase per device. UpdatedAtUtc is the time of the last state change, so it dates a
 * failure, an expiry or a cancellation. Sorted by time; entries still in the future are marked so. When a logged send
 * was accepted, its "Accepted by Firebase on n devices" replaces the row's own "Accepted by Firebase".
 */
export function buildTimeline(row: NotificationLogRowModel, now: Date, unknownDevice = 'Unknown device'): TimelineEntry[] {
  const nowMs = now.getTime();
  const future = (at: string) => Date.parse(at) > nowMs;
  const dispatches = row.dispatches ?? [];
  const entries: TimelineEntry[] = [
    {atUtc: row.createdAtUtc, label: 'Planned', tone: ''},
    {atUtc: row.sendAtUtc, label: 'Due to be sent', tone: future(row.sendAtUtc) ? 'future' : ''},
  ];
  const acceptedLogged = dispatches.some((d) => d.kind === NotificationDispatchKind.TaskReminder && d.successCount > 0);
  if (row.sentAtUtc && !acceptedLogged) {
    entries.push({atUtc: row.sentAtUtc, label: 'Accepted by Firebase', tone: ''});
  }
  for (const send of dispatches) {
    entries.push(...dispatchTimeline(send, unknownDevice));
  }
  if (row.withdrawnAtUtc) {
    entries.push({atUtc: row.withdrawnAtUtc, label: 'Withdrawn from the phone', tone: ''});
  }
  switch (row.state) {
    case NotificationState.Failed:
      entries.push(row.sentAtUtc
        ? {atUtc: row.updatedAtUtc, label: 'Withdraw failed', tone: 'err', code: row.lastError}
        : {
          atUtc: row.updatedAtUtc, label: 'Failed after {{attempts}} attempts', params: {attempts: row.attempts},
          tone: 'err', code: row.lastError,
        });
      break;
    case NotificationState.Expired:
      entries.push({
        atUtc: row.updatedAtUtc, label: 'Expired – not sent before the task started', tone: 'warn', code: row.lastError,
      });
      break;
    case NotificationState.Cancelled:
      entries.push({atUtc: row.updatedAtUtc, label: 'Cancelled before sending', tone: ''});
      break;
    case NotificationState.Pending:
      if (!future(row.sendAtUtc)) {
        entries.push({
          atUtc: now.toISOString(), label: 'Waiting in the queue', tone: 'warn', code: row.lastError,
        });
      }
      break;
    case NotificationState.Sending:
      entries.push({atUtc: row.updatedAtUtc, label: 'Being sent', tone: 'future'});
      break;
    case NotificationState.WithdrawPending:
    case NotificationState.Withdrawing:
      entries.push({atUtc: row.updatedAtUtc, label: 'Being withdrawn', tone: 'future'});
      break;
  }
  entries.push({atUtc: row.plannedStartUtc, label: 'Task starts', tone: future(row.plannedStartUtc) ? 'future' : ''});
  // Stable sort: entries at the same instant keep their logical order.
  return entries
    .map((e, i) => ({e, i}))
    .sort((a, b) => Date.parse(a.e.atUtc) - Date.parse(b.e.atUtc) || a.i - b.i)
    .map((x) => x.e);
}

export interface ChartSegment {
  y: number;
  h: number;
}

export interface ChartBar {
  /** The local date, yyyy-MM-dd. */
  key: string;
  x: number;
  width: number;
  sent: ChartSegment;
  failed: ChartSegment;
  expired: ChartSegment;
  /** Whether to print the day under the bar (every `labelStep`-th day counted back from the last, which always has one). */
  showLabel: boolean;
  counts: NotificationLogDayModel;
}

export interface ChartModel {
  bars: ChartBar[];
  ticks: {y: number; value: number}[];
  max: number;
}

/** Geometry of the stacked day chart's SVG (viewBox 0 0 560 190): accepted at the bottom, failed, then expired. */
export const CHART = {width: 560, height: 190, left: 40, right: 556, top: 20, base: 160};

/** The smallest 1/2/5×10ⁿ step that splits `max` into at most four steps. */
export function niceMax(max: number): number {
  if (max <= 4) {
    return 4;
  }
  const raw = max / 4;
  const magnitude = Math.pow(10, Math.floor(Math.log10(raw)));
  const step = [1, 2, 5, 10].map((m) => m * magnitude).find((s) => s >= raw) ?? 10 * magnitude;
  return step * 4;
}

/** The axis labels never render smaller than this many CSS pixels, however narrow the chart gets. */
export const CHART_MIN_LABEL_PX = 11;

/**
 * The label font size in viewBox units for a chart drawn `renderedWidth` CSS pixels wide: the viewBox scales with the
 * width, so a phone-width chart needs larger units to keep the labels at CHART_MIN_LABEL_PX. Never below that size.
 */
export function chartFontSize(renderedWidth: number): number {
  if (renderedWidth <= 0) {
    return CHART_MIN_LABEL_PX;
  }
  return Math.max(CHART_MIN_LABEL_PX, (CHART_MIN_LABEL_PX * CHART.width) / renderedWidth);
}

/** Every how many days a date label fits: a "dd.M" label is about 3em wide; at least every second day. */
export function chartLabelStep(dayCount: number, fontSize: number): number {
  const slot = (CHART.right - CHART.left) / dayCount;
  return Math.max(2, Math.ceil((3 * fontSize) / slot));
}

export function chartModel(days: NotificationLogDayModel[], fontSize = CHART_MIN_LABEL_PX): ChartModel {
  const step = chartLabelStep(days.length, fontSize);
  const max = niceMax(Math.max(0, ...days.map((d) => d.sent + d.failed + d.expired)));
  const plot = CHART.base - CHART.top;
  const scale = plot / max;
  const slot = days.length ? (CHART.right - CHART.left) / days.length : 0;
  const width = Math.max(2, Math.min(28, slot * 0.6));
  const bars = days.map((day, i) => {
    const x = CHART.left + i * slot + (slot - width) / 2;
    const sentH = day.sent * scale;
    const failedH = day.failed * scale;
    const expiredH = day.expired * scale;
    return {
      key: day.day,
      x,
      width,
      sent: {y: CHART.base - sentH, h: sentH},
      failed: {y: CHART.base - sentH - failedH, h: failedH},
      expired: {y: CHART.base - sentH - failedH - expiredH, h: expiredH},
      showLabel: (days.length - 1 - i) % step === 0,
      counts: day,
    };
  });
  const ticks = [0, 1, 2, 3, 4].map((k) => ({y: CHART.base - (plot * k) / 4, value: (max * k) / 4}));
  return {bars, ticks, max};
}

export type StripTone = 'ok' | 'err' | 'warn' | 'none';

/** One strip cell's colour: a failure wins, then waiting/expired, then accepted; a quiet day is grey. */
export function stripTone(day: NotificationLogWorkerDayModel): StripTone {
  if (day.failed > 0) {
    return 'err';
  }
  if (day.expired + day.pending > 0) {
    return 'warn';
  }
  return day.sent > 0 ? 'ok' : 'none';
}

export type WorkerHealth = 'failed' | 'queued' | 'noDevice' | 'ok';

export const WORKER_HEALTH_META: Record<WorkerHealth, {label: string; tone: ChipTone}> = {
  failed: {label: 'Has errors', tone: 'failed'},
  queued: {label: 'Waiting or expired', tone: 'expired'},
  noDevice: {label: 'No device', tone: 'cancelled'},
  ok: {label: 'OK', tone: 'sent'},
};

export function workerHealth(worker: NotificationLogWorkerModel): WorkerHealth {
  if (worker.days.some((d) => d.failed > 0)) {
    return 'failed';
  }
  if (worker.days.some((d) => d.expired + d.pending > 0)) {
    return 'queued';
  }
  return worker.devices.length === 0 ? 'noDevice' : 'ok';
}

/** Two initials for the avatar; "?" for a worker whose site no longer exists. */
export function initials(name: string | null): string {
  const parts = (name ?? '').trim().split(/\s+/).filter(Boolean);
  return parts.length ? parts.slice(0, 2).map((p) => p[0].toUpperCase()).join('') : '?';
}

// ---------------------------------------------------------------------------------------------- send log (phase 2)

/** The send log is kept a year (the server caps any period at 366 days). */
export const SEND_LOG_PERIOD_OPTIONS: {days: number; label: string}[] = [
  ...PERIOD_OPTIONS,
  {days: 90, label: 'Last 90 days'},
  {days: 365, label: 'Last 365 days'},
];

export interface KindMeta {
  label: string;
  icon: string;
  /** A push the worker never sees (a data message). */
  silent: boolean;
}

export const KIND_META: Record<NotificationDispatchKind, KindMeta> = {
  [NotificationDispatchKind.TaskReminder]: {label: 'Task reminder', icon: 'alarm', silent: false},
  [NotificationDispatchKind.TaskReminderWithdraw]: {label: 'Reminder withdrawn', icon: 'undo', silent: true},
  [NotificationDispatchKind.CalendarChangeSilent]: {label: 'Calendar change (silent)', icon: 'sync', silent: true},
  [NotificationDispatchKind.TailBiteOutbreak]: {label: 'Tail biting', icon: 'pets', silent: false},
  [NotificationDispatchKind.AdhocReminder]: {label: 'Adhoc reminder', icon: 'bolt', silent: false},
  [NotificationDispatchKind.TailBiteDailyReminder]: {label: 'Tail biting, daily reminder', icon: 'pets', silent: false},
  [NotificationDispatchKind.ChemicalAlert]: {label: 'Chemical alert', icon: 'science', silent: false},
  [NotificationDispatchKind.ChemicalAlertSummary]: {label: 'Chemical alert summary', icon: 'science', silent: false},
};

export function kindMeta(kind: NotificationDispatchKind): KindMeta {
  return KIND_META[kind] ?? {label: String(kind), icon: 'notifications', silent: false};
}

/**
 * The overview's row types: task reminders, and the visible sends listed next to them (NotificationLogOverviewKinds
 * on the server). Not the silent kinds, and a reminder's own send stays on its row.
 */
export const OVERVIEW_KINDS: NotificationDispatchKind[] = [
  NotificationDispatchKind.TaskReminder,
  NotificationDispatchKind.TailBiteOutbreak,
  NotificationDispatchKind.AdhocReminder,
  NotificationDispatchKind.TailBiteDailyReminder,
  NotificationDispatchKind.ChemicalAlert,
  NotificationDispatchKind.ChemicalAlertSummary,
];

/** The overview's type filter, labelled like the send log's. */
export const OVERVIEW_KIND_OPTIONS: {kind: NotificationDispatchKind; label: string}[] =
  OVERVIEW_KINDS.map((kind) => ({kind, label: KIND_META[kind].label}));

/** Whether an overview row is a task reminder from the outbox (a row without a kind is one). */
export function isTaskReminderRow(row: Pick<NotificationLogRowModel, 'kind'>): boolean {
  return (row.kind ?? NotificationDispatchKind.TaskReminder) === NotificationDispatchKind.TaskReminder;
}

/**
 * An overview row's identity: a reminder and a send can share an id, so a send's key carries its kind. A reminder's
 * key is its id alone, as before the sends were listed (the DOM ids keep their shape).
 */
export function rowKey(row: Pick<NotificationLogRowModel, 'kind' | 'id'>): string {
  return isTaskReminderRow(row) ? String(row.id) : `${row.kind}-${row.id}`;
}

/** The send the device panel and the dots show: a reminder's last reminder send, or a send row's own send. */
export function rowSend(row: NotificationLogRowModel): NotificationLogDispatchModel | null {
  return isTaskReminderRow(row) ? reminderSend(row) : row.dispatches?.[0] ?? null;
}

/** A reminder's full timeline (buildTimeline); a send row's is only its send (dispatchTimeline). */
export function rowTimeline(row: NotificationLogRowModel, now: Date, unknownDevice = 'Unknown device'): TimelineEntry[] {
  return isTaskReminderRow(row)
    ? buildTimeline(row, now, unknownDevice)
    : (row.dispatches ?? []).flatMap((send) => dispatchTimeline(send, unknownDevice));
}

/** A line of the message column: stored `text` shown as is, or an i18n `key` with its parameters. */
export interface RowText {
  text?: string;
  key?: string;
  params?: Record<string, string | number>;
}

/**
 * The message column's title: an outbreak alert names its pen ("Tail biting in Stald A › Sti 14"); every other row
 * shows its stored title, or its kind when a send stored none. Stored text is never passed through translate.
 */
export function rowTitle(row: NotificationLogRowModel): RowText {
  if (row.kind === NotificationDispatchKind.TailBiteOutbreak && row.subject?.locationPath) {
    return {key: 'Tail biting in {{location}}', params: {location: row.subject.locationPath}};
  }
  return row.title ? {text: row.title} : {key: kindMeta(row.kind ?? NotificationDispatchKind.TaskReminder).label};
}

/**
 * The message column's subtitle. An outbreak alert: who registered it and when (local time; with the date when that
 * is not the row's day). An adhoc reminder: due today / yesterday / on its day. Otherwise, or when the subject is
 * gone, the stored body; null when there is none.
 */
export function rowSubtitle(row: NotificationLogRowModel): RowText | null {
  const subject = row.subject;
  if (row.kind === NotificationDispatchKind.TailBiteOutbreak && subject?.registeredByName && subject.registeredAtUtc) {
    const at = new Date(subject.registeredAtUtc);
    const sameDay = at.toDateString() === new Date(row.sendAtUtc).toDateString();
    return {
      key: 'Registered by {{name}} at {{time}}',
      params: {name: subject.registeredByName, time: formatDate(at, sameDay ? 'HH:mm' : 'dd.MM.yyyy HH:mm', 'en-US')},
    };
  }
  if (row.kind === NotificationDispatchKind.AdhocReminder && subject?.planDayKey) {
    if (subject.dueDaysAgo === 0) {
      return {key: 'Reminder: due today'};
    }
    if (subject.dueDaysAgo === 1) {
      return {key: 'Reminder: due yesterday'};
    }
    const [year, month, day] = subject.planDayKey.split('-');
    return {key: 'Reminder: due {{date}}', params: {date: `${day}.${month}.${year}`}};
  }
  return row.body ? {text: row.body} : null;
}

/** The kind filter: silent calendar pushes are never a row (they are daily counts), so they are not offered. */
export const KIND_FILTER_OPTIONS: {kind: NotificationDispatchKind; label: string}[] = (
  Object.keys(KIND_META).map(Number) as NotificationDispatchKind[])
  .filter((k) => k !== NotificationDispatchKind.CalendarChangeSilent)
  .map((kind) => ({kind, label: KIND_META[kind].label}));

export const OUTCOME_META: Record<NotificationDispatchOutcome, StateMeta> = {
  [NotificationDispatchOutcome.AllAccepted]: {label: 'Accepted by Firebase', icon: 'check', tone: 'sent'},
  [NotificationDispatchOutcome.Partial]: {label: 'Partly failed', icon: 'warning', tone: 'expired'},
  [NotificationDispatchOutcome.AllFailed]: {label: 'Failed', icon: 'error', tone: 'failed'},
  [NotificationDispatchOutcome.NoDevices]: {label: 'No device', icon: 'phonelink_off', tone: 'cancelled'},
};

export function outcomeMeta(outcome: NotificationDispatchOutcome): StateMeta {
  return OUTCOME_META[outcome] ?? {label: String(outcome), icon: 'help', tone: 'cancelled'};
}

export const OUTCOME_FILTER_OPTIONS: {outcome: NotificationDispatchOutcome; label: string}[] = [
  NotificationDispatchOutcome.AllAccepted, NotificationDispatchOutcome.Partial, NotificationDispatchOutcome.AllFailed,
  NotificationDispatchOutcome.NoDevices,
].map((outcome) => ({outcome, label: OUTCOME_META[outcome].label}));

export type DeviceDot = 'ok' | 'err' | 'warn' | 'none';

/** More devices than this get no dots, only the counts. */
export const MAX_DEVICE_DOTS = 8;

/**
 * One dot per targeted device: accepted, failed, pruned (invalid token removed) and never tried. Pruned devices are
 * among the failures. Empty when there are more than MAX_DEVICE_DOTS devices.
 */
export function deviceDots(row: Pick<NotificationSendLogRowModel, 'deviceCount' | 'successCount' | 'failureCount' | 'prunedCount'>): DeviceDot[] {
  if (row.deviceCount > MAX_DEVICE_DOTS) {
    return [];
  }
  const pruned = Math.min(row.prunedCount, row.failureCount);
  const failed = row.failureCount - pruned;
  const untried = untriedDevices(row);
  return [
    ...Array<DeviceDot>(row.successCount).fill('ok'),
    ...Array<DeviceDot>(failed).fill('err'),
    ...Array<DeviceDot>(pruned).fill('warn'),
    ...Array<DeviceDot>(untried).fill('none'),
  ].slice(0, MAX_DEVICE_DOTS);
}

/**
 * The overview row's device dots: a reminder's last logged send's or a send row's own (as in the send log), or one
 * hollow dot per device a waiting reminder would go to; no dots, only the count, above MAX_DEVICE_DOTS devices. Null
 * when neither is known (not logged, or sent before the send log existed).
 */
export function rowDevices(row: NotificationLogRowModel): {dots: DeviceDot[]; count: number} | null {
  const send = rowSend(row);
  if (send) {
    return {dots: deviceDots(send), count: send.deviceCount};
  }
  const target = row.targetDeviceCount;
  if (target == null) {
    return null;
  }
  return {dots: target > MAX_DEVICE_DOTS ? [] : Array<DeviceDot>(target).fill('none'), count: target};
}

/** Devices a send targeted but never tried (neither accepted nor failed). */
export function untriedDevices(row: Pick<NotificationSendLogRowModel, 'deviceCount' | 'successCount' | 'failureCount'>): number {
  return Math.max(0, row.deviceCount - row.successCount - row.failureCount);
}

/** A tablet by its model name, else a phone when the platform is known. */
export function deviceIcon(platform: string | null, model: string | null): string {
  if (/tab|ipad/i.test(model ?? '')) {
    return 'tablet_android';
  }
  if (platform) {
    return 'smartphone';
  }
  return 'devices_other';
}

/**
 * Whether a click on a table row should toggle its expansion: not when it hit a link or control (the chevron too,
 * which toggles itself) and not when it ended a text selection.
 */
export function isRowToggleClick(event: MouseEvent): boolean {
  const target = event.target as Element | null;
  const onControl = target?.closest('a, button, input, select, textarea, label, [role="button"]');
  return !onControl && !window.getSelection()?.toString();
}

/** Above this many days the silent strip shows one bar per week, so it always fits a phone. */
export const SILENT_STRIP_MAX_DAY_BARS = 90;

export interface SilentBar extends NotificationSilentDayModel {
  /** The first day of the bar (yyyy-MM-dd): the day itself, or the week's start. */
  day: string;
  week: boolean;
}

/** One bar per day, or per 7 days (labelled by their first day) when the period is longer than 90 days. */
export function silentBars(days: NotificationSilentDayModel[]): SilentBar[] {
  if (days.length <= SILENT_STRIP_MAX_DAY_BARS) {
    return days.map((d) => ({...d, week: false}));
  }
  const bars: SilentBar[] = [];
  for (let i = 0; i < days.length; i += 7) {
    const week = days.slice(i, i + 7);
    bars.push({
      day: week[0].day,
      week: true,
      dispatches: week.reduce((n, d) => n + d.dispatches, 0),
      accepted: week.reduce((n, d) => n + d.accepted, 0),
      failed: week.reduce((n, d) => n + d.failed, 0),
    });
  }
  return bars;
}
