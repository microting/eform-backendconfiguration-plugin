import {TranslateService} from '@ngx-translate/core';
import {
  AdhocAreaModel,
  AdhocEventModel,
  AdhocMeModel,
  AdhocPropertyModel,
  AdhocTagModel,
  AdhocTaskModel,
  AdhocTaskStatus,
  AdhocWorkerModel,
} from '../../models';

/**
 * Client-side id -> name resolution + display helpers for the Adhoc
 * dashboard (M5/F5). `AdhocTaskModel` (the wire model, M3-B2/M5-P2/P3)
 * carries only ids (`propertyId`, `areaId`, `createdByWorkerId`,
 * `assignedWorkerIds`, `tagIds`, `completedByWorkerId`) - no name
 * projections - so the table (adhoc-table.component) and side panel
 * (adhoc-task-panel.component) resolve display names from the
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

/** A cell chip: the workspace class(es), an optional translation key and an untranslated suffix (date, time). */
export interface AdhocChip {
  cssClass: string;
  labelKey?: string;
  suffix?: string;
}

const STATUS_CHIPS: Partial<Record<AdhocTaskStatus, AdhocChip>> = {
  [AdhocTaskStatus.ToDistribute]: {cssClass: 'status-chip status-chip--afventer', labelKey: 'To distribute'},
  [AdhocTaskStatus.New]: {cssClass: 'status-chip status-chip--afventer', labelKey: 'New'},
  [AdhocTaskStatus.InProgress]: {cssClass: 'status-chip status-chip--info', labelKey: 'In progress'},
  [AdhocTaskStatus.Done]: {cssClass: 'status-chip status-chip--aktiv', labelKey: 'Finished'},
  [AdhocTaskStatus.Archived]: {cssClass: 'status-chip status-chip--neutral', labelKey: 'Archived task'},
};

/** The task's M6 status; rows without one (legacy) are read from their completed/archived flags. */
export function adhocEffectiveStatus(task: Pick<AdhocTaskModel, 'status' | 'completed' | 'archived'>): AdhocTaskStatus {
  if (task.status != null && task.status !== AdhocTaskStatus.Unspecified) {
    return task.status;
  }
  if (task.archived) {
    return AdhocTaskStatus.Archived;
  }
  if (task.completed) {
    return AdhocTaskStatus.Done;
  }
  return AdhocTaskStatus.New;
}

/** The Status cell (mockup `ST`). */
export function adhocStatusChip(task: Pick<AdhocTaskModel, 'status' | 'completed' | 'archived'>): AdhocChip {
  return STATUS_CHIPS[adhocEffectiveStatus(task)] ?? STATUS_CHIPS[AdhocTaskStatus.New];
}

/** "2026-12-24" -> "24.12" without a Date: the day is tenant-local already and must not be re-zoned. */
function dayMonth(isoDate: string | null | undefined): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(isoDate ?? '');
  return m ? `${m[3]}.${m[2]}` : '';
}

function hourMinute(minutes: number | null | undefined): string {
  if (minutes == null) {
    return '';
  }
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${pad(Math.floor(minutes / 60))}.${pad(minutes % 60)}`;
}

const DEADLINE_CHIPS: Record<string, AdhocChip> = {
  overdue: {cssClass: 'badge badge-error', labelKey: 'Overdue'},
  yesterday: {cssClass: 'badge badge-error', labelKey: 'Yesterday'},
  today: {cssClass: 'status-chip status-chip--neutral', labelKey: 'Today'},
  future: {cssClass: 'status-chip status-chip--neutral'},
};

/**
 * The "Udfør senest" cell (mockup `fristTag`) from the server's `deadlineState`: none "Ikke sat", done "Udført",
 * overdue "Overskredet dd.MM", yesterday "I går", today "I dag", future "dd.MM"; a time is appended when set. A
 * Snarest task (`asap`) shows "Snarest" instead.
 */
export function adhocDeadlineChip(row: AdhocTaskModel): AdhocChip {
  const state = row.deadlineState ?? 'none';
  if (state === 'done') {
    return {cssClass: 'status-chip status-chip--aktiv', labelKey: 'Finished'};
  }
  if (row.asap) {
    return {cssClass: 'badge badge-error', labelKey: 'AdhocAsap'};
  }
  const chip = DEADLINE_CHIPS[state];
  if (!chip) {
    return {cssClass: 'helper-text', labelKey: 'Not set'};
  }
  const date = state === 'overdue' || state === 'future' ? dayMonth(row.deadlineDate) : '';
  const suffix = [date, hourMinute(row.deadlineTimeMinutes)].filter((part) => !!part).join(' ');
  return suffix ? {...chip, suffix} : chip;
}

/**
 * The "Tildelt" cell: groups first, then people (the server's names, else resolved from the workers), joined with
 * ", "; `everyoneLabel` when the task is for everyone and nobody is named; '' when nobody.
 */
export function adhocAssigneeText(row: AdhocTaskModel, workers: AdhocWorkerModel[], everyoneLabel = 'Everyone'): string {
  const people = row.assigneeNames?.length ? row.assigneeNames : resolveWorkerNames(workers, row.assignedWorkerIds);
  const names = [...(row.groupNames ?? []), ...people];
  if (names.length) {
    return names.join(', ');
  }
  return row.executionRule === 1 ? everyoneLabel : '';
}

/** AdhocEventType (base enum numbers, spec §14) -> its name; also the `data-type` of a row in a task's event list (the panel's Historik). */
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

/** Not shown in a task's event list in v1 (spec §14). */
const HIDDEN_EVENT_TYPES = new Set(['PhotoAdded', 'PhotoRemoved', 'Deleted']);

export function adhocEventTypeName(event: AdhocEventModel): string {
  return ADHOC_EVENT_TYPE_NAMES[event.type] ?? '';
}

/** True for the events a task's event list renders (photo and delete events are left out). */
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
 * the actor. `siteName` and `groupName` resolve the ids in recipient lists; unknown ids fall back to the id (groups
 * to `#id`). Redispatched adds "(fjernet: …)" only when something was removed and "med kommentar" only when the
 * event has a comment; a dispatch that removed the deadline says so. Returns '' for the event types Historik does not show.
 */
export function adhocEventText(
  event: AdhocEventModel,
  me: AdhocMeModel | null | undefined,
  t: TranslateService,
  siteName: (siteId: number) => string = (id) => `${id}`,
  groupName: (groupId: number) => string = (id) => `#${id}`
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
    [...(ids ?? []).map((id) => siteName(id) || `${id}`), ...(groups ?? []).map((id) => groupName(id) || `#${id}`)]
      .join(', ');
  const removed = names(event.removedSiteIds, event.removedGroupIds);

  const text = t.instant(`AdhocEvent${type}`, {
    name,
    at,
    time,
    list: names(event.addedSiteIds, event.addedGroupIds),
    removed,
    path: event.folderPath ?? '',
  });
  const deadlineCleared = event.deadlineCleared ? t.instant('AdhocEventDeadlineCleared') : '';
  if (type !== 'Redispatched') {
    return text + deadlineCleared;
  }
  return text
    + (removed ? t.instant('AdhocEventRemovedSuffix', {removed}) : '')
    + (event.comment ? t.instant('AdhocEventWithComment') : '')
    + deadlineCleared;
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
