import {TranslateService} from '@ngx-translate/core';
import {
  AdhocAreaModel,
  AdhocEventModel,
  AdhocMeModel,
  AdhocPropertyModel,
  AdhocTagModel,
  AdhocWorkerModel,
} from '../../models';

/**
 * Client-side id -> name resolution + display helpers for the Adhoc
 * dashboard (M5/F5). `AdhocTaskModel` (the wire model, M3-B2/M5-P2/P3)
 * carries only ids (`propertyId`, `areaId`, `createdByWorkerId`,
 * `assignedWorkerIds`, `tagIds`, `completedByWorkerId`) - no name
 * projections - so the table (adhoc-table.component) and drawer
 * (adhoc-task-drawer.component) resolve display names from the
 * reference-data lists the state facade (AdhocStateService) loads via
 * `getProperties`/`getAreas`/`getWorkers`/`getTags`. Kept as pure functions
 * (no DI) so they're trivially unit-testable and reusable from any
 * component.
 */

export function resolvePropertyName(
  properties: AdhocPropertyModel[],
  id: number | null | undefined
): string {
  if (id == null) {
    return '';
  }
  return properties.find((p) => p.id === id)?.name ?? '';
}

export function resolveAreaName(
  areas: AdhocAreaModel[],
  id: number | null | undefined
): string {
  if (id == null) {
    return '';
  }
  return areas.find((a) => a.id === id)?.name ?? '';
}

export function resolveWorkerName(
  workers: AdhocWorkerModel[],
  workerId: number | null | undefined
): string {
  if (workerId == null) {
    return '';
  }
  return workers.find((w) => w.workerId === workerId)?.displayName ?? '';
}

export function resolveWorkerNames(
  workers: AdhocWorkerModel[],
  workerIds: number[] | null | undefined
): string[] {
  return (workerIds ?? [])
    .map((id) => resolveWorkerName(workers, id))
    .filter((name) => !!name);
}

export function resolveTagNames(
  tags: AdhocTagModel[],
  tagIds: number[] | null | undefined
): string[] {
  return (tagIds ?? [])
    .map((id) => tags.find((t) => t.id === id)?.name)
    .filter((name): name is string => !!name);
}

export interface AssignedToDisplay {
  /** true when the task's `executionRule` is "everyone" (mockup: ALLE pill; may coexist with named assignees). */
  everyone: boolean;
  names: string[];
}

/**
 * Mirrors the mockup's `renderTildeltCell`/mobile's assignment display:
 * `executionRule` (1 = "everyone") and `assignedWorkerIds` are independent
 * (issue #1085) - a task can carry named assignees AND "everyone", so the
 * resolved names always render one pill each, plus an "Alle"/"Everyone"
 * pill when `executionRule` is 1. NO teams (deviation from the
 * mockup/mobile, which also has a team concept - out of scope per the
 * M5 plan).
 */
export function assignedToDisplay(
  executionRule: number,
  assignedWorkerIds: number[] | null | undefined,
  workers: AdhocWorkerModel[]
): AssignedToDisplay {
  return {
    everyone: executionRule === 1,
    names: resolveWorkerNames(workers, assignedWorkerIds),
  };
}

export type DeadlineBand = 'none' | 'overdue' | 'today' | 'soon' | 'far';

export interface DeadlineVisual {
  band: DeadlineBand;
  /** 0-100: width of the progress-bar fill. */
  pct: number;
  /** Whole days from `now` to the deadline (negative = overdue, 0 = today). Null when there is no deadline. */
  days: number | null;
}

/**
 * Deadline progress-bar banding + colors - mirrors the mockup's
 * `deadlineVisual`/`sidsteFristBarColor` (dashboard-mockup/index.html)
 * exactly (band thresholds and fill-% formula), and the M5 plan's own
 * color assignments: overdue #b3261e, today #ef6c00, 1-5 days left
 * #f9a825, 6+ days #2e7d32.
 */
export const DEADLINE_BAND_COLORS: Record<DeadlineBand, string> = {
  overdue: '#b3261e',
  today: '#ef6c00',
  soon: '#f9a825',
  far: '#2e7d32',
  none: '#9e9e9e',
};

function dateOnly(d: Date): Date {
  return new Date(d.getFullYear(), d.getMonth(), d.getDate());
}

function daysBetween(from: Date, to: Date): number {
  const ms = dateOnly(to).getTime() - dateOnly(from).getTime();
  return Math.round(ms / (24 * 60 * 60 * 1000));
}

export function deadlineVisual(
  deadline: string | null | undefined,
  now: Date = new Date()
): DeadlineVisual {
  if (!deadline) {
    return {band: 'none', pct: 0, days: null};
  }
  const deadlineDate = new Date(deadline);
  const d = daysBetween(now, deadlineDate);
  if (d < 0) {
    return {band: 'overdue', pct: 100, days: d};
  }
  if (d === 0) {
    return {band: 'today', pct: 94, days: 0};
  }
  if (d <= 5) {
    return {band: 'soon', pct: 88 - (d - 1) * 5, days: d};
  }
  const pct = Math.max(12, 58 - Math.min(d - 6, 24) * 1.5);
  return {band: 'far', pct: Math.round(pct), days: d};
}

/** AdhocEventType (base enum numbers, spec §14) -> its name; also the `data-type` of a Historik row. */
export const ADHOC_EVENT_TYPE_NAMES: Record<number, string> = {
  1: 'Created',
  2: 'Submitted',
  3: 'Edited',
  4: 'Dispatched',
  5: 'Redispatched',
  6: 'Reassigned',
  7: 'Started',
  8: 'Completed',
  9: 'Uncompleted',
  10: 'Archived',
  11: 'Restored',
  12: 'Deleted',
  13: 'Seen',
  14: 'MovedToFolder',
  15: 'PhotoAdded',
  16: 'PhotoRemoved',
  17: 'RuleApplied',
};

/** Not shown in Historik in v1 (spec §14). */
const HIDDEN_EVENT_TYPES = new Set(['PhotoAdded', 'PhotoRemoved', 'Deleted']);

export function adhocEventTypeName(event: AdhocEventModel): string {
  return ADHOC_EVENT_TYPE_NAMES[event.type] ?? '';
}

/** True for the events Historik renders (photo and delete events are left out). */
export function isVisibleAdhocEvent(event: AdhocEventModel): boolean {
  const name = adhocEventTypeName(event);
  return !!name && !HIDDEN_EVENT_TYPES.has(name);
}

/** The parts of `iso` in the tenant zone, as `dd.MM HH.mm` and `HH.mm` (spec §14). */
function tenantTime(iso: string, timeZone: string | undefined): {at: string; time: string} {
  const parts = new Intl.DateTimeFormat('da-DK', {
    timeZone: timeZone || undefined,
    day: '2-digit',
    month: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    hourCycle: 'h23',
  }).formatToParts(new Date(iso));
  const part = (type: Intl.DateTimeFormatPartTypes) => parts.find((p) => p.type === type)?.value ?? '';
  const time = `${part('hour')}.${part('minute')}`;
  return {at: `${part('day')}.${part('month')} ${time}`, time};
}

/**
 * The Danish (or English) Historik line for one event (spec §14). "dig"/"you" replaces the name when the viewer is
 * the actor. `siteName` resolves site ids in recipient lists; unknown ids fall back to the id. Returns '' for the
 * event types Historik does not show.
 */
export function adhocEventText(
  event: AdhocEventModel,
  me: AdhocMeModel | null | undefined,
  t: TranslateService,
  siteName: (siteId: number) => string = (id) => `${id}`
): string {
  const type = adhocEventTypeName(event);
  if (!isVisibleAdhocEvent(event)) {
    return '';
  }

  const isMe = !!me && (
    (event.actorUserId != null && event.actorUserId === me.userId)
    || (event.actorSiteId != null && event.actorSiteId === me.siteId));
  const name = isMe ? t.instant('AdhocYou') : event.actorName;
  const {at, time} = tenantTime(event.occurredAt, me?.timeZone);
  const names = (ids: number[] | null | undefined, groups?: number[] | null) =>
    [...(ids ?? []).map((id) => siteName(id) || `${id}`), ...(groups ?? []).map((id) => `#${id}`)].join(', ');

  return t.instant(`AdhocEvent${type}`, {
    name,
    at,
    time,
    list: names(event.addedSiteIds, event.addedGroupIds),
    removed: names(event.removedSiteIds, event.removedGroupIds),
    path: event.folderPath ?? '',
  });
}

/**
 * Roving-focus keys of a radiogroup or tablist: ArrowRight/Down the next option, ArrowLeft/Up the previous one
 * (wrapping at both ends), Home the first, End the last; null for any other key.
 */
export function radioKeyTarget(key: string, index: number, count: number): number | null {
  if (count <= 0) {
    return null;
  }
  switch (key) {
    case 'ArrowRight':
    case 'ArrowDown':
      return (index + 1) % count;
    case 'ArrowLeft':
    case 'ArrowUp':
      return (index - 1 + count) % count;
    case 'Home':
      return 0;
    case 'End':
      return count - 1;
    default:
      return null;
  }
}
