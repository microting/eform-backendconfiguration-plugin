import {
  AdhocCommentModel,
  AdhocMeModel,
  AdhocTaskCreateModel,
  AdhocTaskModel,
  AdhocTaskStatus,
} from '../../../../models';
import {adhocEffectiveStatus} from '../../adhoc-display.util';

/** A deadline as the panel edits it: `date` is yyyy-MM-dd in the tenant zone, never re-zoned through `Date`. */
export interface AdhocDeadlineValue {
  date: string | null;
  timeMinutes: number | null;
}

/** The fields Fortryd / Gem cover (O3). Mappe, photos, comments and recipients are applied elsewhere. */
export interface AdhocPanelDraft {
  title: string;
  description: string;
  urgent: boolean;
  propertyId: number | null;
  areaId: number | null;
  tagIds: number[];
  deadline: AdhocDeadlineValue;
}

/** Sites (people) and groups a task is sent to. */
export interface AdhocRecipients {
  siteIds: number[];
  groupIds: number[];
}

/** What the panel shows for a task and the viewer (O13; the server enforces §6.3). */
export interface AdhocPanelActions {
  canEdit: boolean;
  canDispatch: boolean;
  dispatchLabelKey: 'Send out task' | 'Send out task again';
  showComplete: boolean;
  showArchive: boolean;
  showRestore: boolean;
  canDelete: boolean;
  canComment: boolean;
  canMoveFolder: boolean;
  canCreateTag: boolean;
}

export const DEFAULT_TENANT_ZONE = 'Europe/Copenhagen';

/** D-1 defaults for a web create: a deadline reminder at 08:00, no repeat, no first-visibility reminder. */
const DEFAULT_REMINDER_MINUTES = 8 * 60;

const LEADERISH_ROLES = new Set(['owner', 'adhoc', 'leader']);

const sortedNumbers = (ids: number[] | null | undefined): number[] => [...(ids ?? [])].sort((a, b) => a - b);

const sameNumbers = (a: number[], b: number[]): boolean => {
  const x = sortedNumbers(a);
  const y = sortedNumbers(b);
  return x.length === y.length && x.every((v, i) => v === y[i]);
};

export function draftFromTask(task: AdhocTaskModel | null): AdhocPanelDraft {
  return {
    title: task?.title ?? '',
    description: task?.description ?? '',
    urgent: !!task?.urgent,
    propertyId: task?.propertyId ?? null,
    areaId: task?.areaId ?? null,
    tagIds: [...(task?.tagIds ?? [])],
    deadline: {date: task?.deadlineDate ?? null, timeMinutes: task?.deadlineTimeMinutes ?? null},
  };
}

function sameDeadline(a: AdhocDeadlineValue, b: AdhocDeadlineValue): boolean {
  return (a.date ?? null) === (b.date ?? null) && (a.timeMinutes ?? null) === (b.timeMinutes ?? null);
}

/** Everything but the deadline. */
function sameFields(base: AdhocPanelDraft, draft: AdhocPanelDraft): boolean {
  return base.title.trim() === draft.title.trim()
    && base.description.trim() === draft.description.trim()
    && base.urgent === draft.urgent
    && base.propertyId === draft.propertyId
    && base.areaId === draft.areaId
    && sameNumbers(base.tagIds, draft.tagIds);
}

export function isDraftDirty(base: AdhocPanelDraft, draft: AdhocPanelDraft): boolean {
  return !sameFields(base, draft) || !sameDeadline(base.deadline, draft.deadline);
}

export function isOnlyDeadlineDirty(base: AdhocPanelDraft, draft: AdhocPanelDraft): boolean {
  return sameFields(base, draft) && !sameDeadline(base.deadline, draft.deadline);
}

/**
 * The PUT body of Gem: the draft's fields, the hidden D-1 fields echoed from the loaded task, assignees and photos
 * left alone (null lists + skip flags) and the version the edit started from.
 */
export function buildUpdateModel(task: AdhocTaskModel, draft: AdhocPanelDraft): AdhocTaskCreateModel {
  return {
    title: draft.title.trim(),
    description: draft.description,
    urgent: draft.urgent,
    propertyId: draft.propertyId ?? task.propertyId,
    areaId: draft.areaId,
    tagIds: [...draft.tagIds],
    photoIds: null,
    visibleFrom: task.visibleFrom,
    deadline: null,
    visibleReminder: task.visibleReminder,
    deadlineReminder: task.deadlineReminder,
    deadlineReminderRepeat: task.deadlineReminderRepeat,
    visibleReminderTimeMinutes: task.visibleReminderTimeMinutes,
    deadlineReminderTimeMinutes: task.deadlineReminderTimeMinutes,
    executionRule: task.executionRule,
    assignedWorkerIds: null,
    deadlineDate: draft.deadline.date,
    deadlineTimeMinutes: draft.deadline.date ? draft.deadline.timeMinutes : null,
    skipAssigneeReconcile: true,
    skipPhotoReconcile: true,
    expectedEditVersion: task.editVersion ?? 0,
  };
}

/** The POST body of "Opret opgave" / "Opret og udsend" (O6): the server makes it fordel or ny from the recipients. */
export function buildCreateModel(
  draft: AdhocPanelDraft,
  recipients: AdhocRecipients,
  folderId: number | null,
  clientRequestId: string
): AdhocTaskCreateModel {
  return {
    title: draft.title.trim(),
    description: draft.description,
    urgent: draft.urgent,
    propertyId: draft.propertyId,
    areaId: draft.areaId,
    tagIds: [...draft.tagIds],
    photoIds: [],
    visibleFrom: null,
    deadline: null,
    visibleReminder: false,
    deadlineReminder: true,
    deadlineReminderRepeat: 0,
    visibleReminderTimeMinutes: DEFAULT_REMINDER_MINUTES,
    deadlineReminderTimeMinutes: DEFAULT_REMINDER_MINUTES,
    executionRule: 0,
    assignedWorkerIds: [...recipients.siteIds],
    groupIds: [...recipients.groupIds],
    folderId,
    deadlineDate: draft.deadline.date,
    deadlineTimeMinutes: draft.deadline.date ? draft.deadline.timeMinutes : null,
    clientRequestId,
  };
}

export function emptyRecipients(): AdhocRecipients {
  return {siteIds: [], groupIds: []};
}

/** A REST answer that succeeded and carries its model. */
export function isOk<T>(res: {success?: boolean; model?: T} | null | undefined): res is {success: true; model: T} {
  return !!res && !!res.success && res.model != null;
}

export function recipientsOf(task: AdhocTaskModel | null): AdhocRecipients {
  return {siteIds: sortedNumbers(task?.assignedWorkerIds), groupIds: sortedNumbers(task?.groupIds)};
}

export function recipientDiff(
  current: AdhocRecipients,
  pending: AdhocRecipients
): {added: AdhocRecipients; removed: AdhocRecipients; changed: boolean} {
  const minus = (a: number[], b: number[]) => a.filter((id) => !b.includes(id));
  const added = {siteIds: minus(pending.siteIds, current.siteIds), groupIds: minus(pending.groupIds, current.groupIds)};
  const removed = {siteIds: minus(current.siteIds, pending.siteIds), groupIds: minus(current.groupIds, pending.groupIds)};
  const changed = !!(added.siteIds.length || added.groupIds.length || removed.siteIds.length || removed.groupIds.length);
  return {added, removed, changed};
}

export function hasRecipients(r: AdhocRecipients): boolean {
  return r.siteIds.length > 0 || r.groupIds.length > 0;
}

const pad2 = (n: number) => String(n).padStart(2, '0');

/** The parts of `instant` in `timeZone`, by name (year, month, day, hour, minute). */
function zonedParts(instant: Date, timeZone: string | undefined): Record<string, string> {
  const parts = new Intl.DateTimeFormat('en-CA', {
    timeZone: timeZone || DEFAULT_TENANT_ZONE,
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    hourCycle: 'h23',
  }).formatToParts(instant);
  return Object.fromEntries(parts.map((p) => [p.type, p.value]));
}

/** Today in the tenant zone as yyyy-MM-dd (not the browser's day). */
export function tenantToday(timeZone?: string, now: Date = new Date()): string {
  const p = zonedParts(now, timeZone);
  return `${p.year}-${p.month}-${p.day}`;
}

function parseIso(isoDate: string): {y: number; m: number; d: number} {
  const [y, m, d] = isoDate.split('-').map((v) => parseInt(v, 10));
  return {y, m, d};
}

function toIso(utc: Date): string {
  return `${utc.getUTCFullYear()}-${pad2(utc.getUTCMonth() + 1)}-${pad2(utc.getUTCDate())}`;
}

/** Calendar arithmetic on the y/m/d (UTC as a plain calendar, no zone shifts). */
export function addDays(isoDate: string, days: number): string {
  const {y, m, d} = parseIso(isoDate);
  return toIso(new Date(Date.UTC(y, m - 1, d + days)));
}

/** ISO 8601 week number (weeks start Monday; week 1 holds the year's first Thursday). */
export function isoWeek(isoDate: string): number {
  const {y, m, d} = parseIso(isoDate);
  const date = new Date(Date.UTC(y, m - 1, d));
  const weekday = date.getUTCDay() || 7;
  date.setUTCDate(date.getUTCDate() + 4 - weekday);
  const yearStart = Date.UTC(date.getUTCFullYear(), 0, 1);
  return Math.ceil(((date.getTime() - yearStart) / 86400000 + 1) / 7);
}

/** The month (0-11) as Monday-first weeks with their ISO week numbers; 4-6 rows. */
export function monthGrid(year: number, month: number): {week: number; days: {date: string; inMonth: boolean}[]}[] {
  const first = new Date(Date.UTC(year, month, 1));
  const offset = (first.getUTCDay() + 6) % 7;
  const lastDay = new Date(Date.UTC(year, month + 1, 0)).getUTCDate();
  const rows: {week: number; days: {date: string; inMonth: boolean}[]}[] = [];
  let cursor = addDays(toIso(first), -offset);
  const monthPrefix = `${year}-${pad2(month + 1)}-`;
  const lastIso = `${monthPrefix}${pad2(lastDay)}`;
  while (cursor <= lastIso) {
    const days = Array.from({length: 7}, (_, i) => {
      const date = addDays(cursor, i);
      return {date, inMonth: date.startsWith(monthPrefix)};
    });
    rows.push({week: isoWeek(cursor), days});
    cursor = addDays(cursor, 7);
  }
  return rows;
}

/** 'yyyy-MM-dd' -> 'dd.MM.yyyy'. */
export function formatIsoDate(isoDate: string | null | undefined): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(isoDate ?? '');
  return m ? `${m[3]}.${m[2]}.${m[1]}` : '';
}

/** The toast's deadline as the server's J9 writes it: '' | 'dd.MM.yyyy' | 'dd.MM.yyyy kl. HH.mm'. */
export function formatToastDeadline(value: AdhocDeadlineValue): string {
  const date = formatIsoDate(value.date);
  if (!date) {
    return '';
  }
  return value.timeMinutes == null
    ? date
    : `${date} kl. ${pad2(Math.floor(value.timeMinutes / 60))}.${pad2(value.timeMinutes % 60)}`;
}

/** 'dd.MM HH.mm' of an instant in the tenant zone (the panel header, as Historik's Created line). */
export function formatTenantStamp(iso: string | null | undefined, timeZone?: string): string {
  if (!iso) {
    return '';
  }
  const p = zonedParts(new Date(iso), timeZone);
  return `${p.day}.${p.month} ${p.hour}.${p.minute}`;
}

/** A UUID per click (idempotency key, spec §10.2); falls back where crypto.randomUUID is missing (plain http). */
export function newClientRequestId(): string {
  const c = globalThis.crypto;
  if (c?.randomUUID) {
    return c.randomUUID();
  }
  const bytes = new Uint8Array(16);
  if (c?.getRandomValues) {
    c.getRandomValues(bytes);
  } else {
    for (let i = 0; i < 16; i++) {
      bytes[i] = Math.floor(Math.random() * 256);
    }
  }
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

/** The C10 comment header in the tenant zone: '[Jane Doe; 09.12.2026; kl: 14:05]'. */
export function commentHeader(comment: AdhocCommentModel, timeZone?: string): string {
  const p = zonedParts(new Date(comment.createdAt), timeZone);
  return `[${comment.authorName ?? ''}; ${p.day}.${p.month}.${p.year}; kl: ${p.hour}:${p.minute}]`;
}

export function isLeaderish(me: AdhocMeModel | null | undefined): boolean {
  return !!me && LEADERISH_ROLES.has(me.role);
}

/** The viewer made the task: same site, or the web user of its Created event. */
export function isCreator(task: AdhocTaskModel, me: AdhocMeModel | null | undefined): boolean {
  if (!me) {
    return false;
  }
  if (me.siteId != null && me.siteId !== 0 && task.createdByWorkerId === me.siteId) {
    return true;
  }
  return me.userId != null
    && (task.events ?? []).some((e) => e.type === 1 && e.actorUserId != null && e.actorUserId === me.userId);
}

export function panelActions(task: AdhocTaskModel, me: AdhocMeModel | null): AdhocPanelActions {
  const status = adhocEffectiveStatus(task);
  const archived = status === AdhocTaskStatus.Archived;
  const leader = isLeaderish(me);
  const mine = leader || isCreator(task, me);
  return {
    canEdit: mine && !archived,
    canDispatch: leader && !archived,
    dispatchLabelKey: status === AdhocTaskStatus.ToDistribute ? 'Send out task' : 'Send out task again',
    showComplete: status === AdhocTaskStatus.New || status === AdhocTaskStatus.InProgress,
    showArchive: mine && !archived,
    showRestore: leader && archived,
    canDelete: mine,
    canComment: !archived,
    canMoveFolder: leader && !archived,
    canCreateTag: leader,
  };
}
