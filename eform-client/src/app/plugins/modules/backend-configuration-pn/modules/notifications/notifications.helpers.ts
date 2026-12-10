import {
  NotificationLogDayModel,
  NotificationLogRowModel,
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
  [NotificationState.Expired]: {label: 'Expired', icon: 'hourglass_disabled', tone: 'expired'},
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

/**
 * The row's life from its own timestamps: created, due, accepted / withdrawn, how it ended, and the task's start.
 * UpdatedAtUtc is the time of the last state change, so it dates a failure, an expiry or a cancellation. Sorted by
 * time; entries still in the future are marked so.
 */
export function buildTimeline(row: NotificationLogRowModel, now: Date): TimelineEntry[] {
  const nowMs = now.getTime();
  const future = (at: string) => Date.parse(at) > nowMs;
  const entries: TimelineEntry[] = [
    {atUtc: row.createdAtUtc, label: 'Planned', tone: ''},
    {atUtc: row.sendAtUtc, label: 'Due to be sent', tone: future(row.sendAtUtc) ? 'future' : ''},
  ];
  if (row.sentAtUtc) {
    entries.push({atUtc: row.sentAtUtc, label: 'Accepted by Firebase', tone: ''});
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
