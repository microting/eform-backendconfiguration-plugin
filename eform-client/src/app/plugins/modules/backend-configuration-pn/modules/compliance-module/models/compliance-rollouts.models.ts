/**
 * TypeScript mirrors of the rollout API (Infrastructure/Models/ComplianceRollouts/ControlRolloutModels.cs), camelCase
 * as the host serialises them. Enums travel as their numbers.
 */

/** Microting.EformBackendConfigurationBase ControlChange. A preview row without one is skipped ("Springes over"). */
export enum ControlChange {
  New = 1,
  Changed = 2,
  Unchanged = 3,
  LeftOut = 4,
}

/** One rollout in the list. */
export interface ControlRolloutListItemModel {
  id: number;
  name: string;
  controlSetId: number;
  setName: string;
  propertyCount: number;
  lastRun: ControlRolloutRunModel | null;
}

/** A rollout as the dialog edits it. On save id and the read-only property facts are ignored. */
export interface ControlRolloutModel {
  id: number;
  controlSetId: number;
  name: string;
  /**
   * Sent as the plain local date "yyyy-MM-dd" (the server keeps its date part). It comes back as a date-time that
   * the host's DateInterceptor may have turned into a Date; read it with rolloutStartDate.
   */
  defaultStartDate: string | Date;
  defaultWorkerTagId: number;
  /** The hour the tasks show in the calendar, 0 to 23.5. */
  startHour: number;
  /** Hours in the calendar, more than 0. */
  duration: number;
  properties: ControlRolloutPropertyModel[];
  /**
   * The plan per task (E2, step 2 "Planlæg"): one row per live row of the set. Left out on save, the one-step
   * rollout of before (one start date and group for all). Read: the stored rows (a set row added since with the defaults), or null for a rollout saved without a plan.
   */
  templates?: ControlRolloutTemplateModel[] | null;
  /** Read only: the runs the rollout has had. */
  runCount?: number;
}

/** One task's plan: its start date ("yyyy-MM-dd" on save) and worker group (0: unassigned). */
export interface ControlRolloutTemplateModel {
  controlSetTemplateId: number;
  startDate: string | Date | null;
  workerTagId: number | null;
}

/** What step 2 of a run asks the server. */
export interface ControlRolloutPlanRequestModel {
  controlSetId: number;
  /** The set's rollout run again, or 0. */
  rolloutId: number;
  propertyIds: number[];
}

/** The set's tasks and the groups on the chosen properties. */
export interface ControlRolloutPlanModel {
  tasks: ControlRolloutPlanTaskModel[];
  /** Only groups with a live member on at least one chosen property. */
  groups: ControlRolloutPlanGroupModel[];
}

export interface ControlRolloutPlanTaskModel {
  controlSetTemplateId: number;
  controlTemplateId: number;
  name: string;
  /** "Miljøtilsyn › Kontrolplan"; '' outside a folder. */
  folderPath: string;
  fieldCount: number;
  rhythmText: string;
  /** Other setups that already have the task on some chosen properties: it is skipped there. */
  existsVia: ControlRolloutPlanExistsModel[];
}

export interface ControlRolloutPlanExistsModel {
  rolloutName: string;
  propertyCount: number;
}

export interface ControlRolloutPlanGroupModel {
  id: number;
  name: string;
  /** The chosen properties the group has a live member on. */
  propertyCount: number;
  propertyIdsWithout: number[];
}

export interface ControlRolloutPropertyModel {
  propertyId: number;
  /** Read only. */
  propertyName: string;
  /** The property's own group; null uses the rollout's default. */
  workerTagId: number | null;
  /** Read only: the effective group has a live member on the property. */
  groupHasMembers: boolean;
}

/** A run of a rollout; the browser runs propertyIds one request at a time, in this order. */
export interface ControlRolloutRunModel {
  runId: number;
  runNumber: number;
  propertyIds: number[];
  startedAt: string | Date;
  finishedAt: string | Date | null;
  new: number;
  changed: number;
  unchanged: number;
  leftOut: number;
  failed: number;
}

/** One control of the preview. */
export interface ControlPreviewRowModel {
  propertyId: number;
  propertyName: string;
  controlTemplateId: number;
  /** The control's Danish name, "<template> – <place>". */
  name: string;
  propertyLocationId: number | null;
  /** Null when the control is skipped. */
  change: ControlChange | null;
  /** "findes allerede via <rollout>" or "Ingen felter vises". */
  skippedReason: string | null;
  /** What the run writes, e.g. the rhythm "Hver uge"; "Med i udrulningen igen" on a control that comes back. */
  details: string[];
  overwritesLocalEdit: boolean;
}

/** What one property request did. Messages are the server's Danish texts, one per control that failed or was skipped. */
export interface ControlPropertyRunResultModel {
  new: number;
  changed: number;
  unchanged: number;
  leftOut: number;
  skipped: number;
  failed: number;
  messages: string[];
}

/** "yyyy-MM-dd" of a year, a month from 1 and a day. */
function formatDate(year: number, month: number, day: number): string {
  return `${String(year).padStart(4, '0')}-${String(month).padStart(2, '0')}-${String(day).padStart(2, '0')}`;
}

/**
 * A date the server sends as a date-time ("2027-01-06T00:00:00"), as "yyyy-MM-dd"; '' for none. The host's
 * DateInterceptor (eform-angular-frontend common/interceptors/date.interceptor.ts) turns every such string in a
 * response into a Date with date-fns parseJSON, which reads a string without a zone as UTC: so the value is either
 * the text or midnight UTC of the date, and the UTC parts are read so no time zone shifts the day.
 */
export function serverDate(value: string | Date | null | undefined): string {
  if (value instanceof Date) {
    return formatDate(value.getUTCFullYear(), value.getUTCMonth() + 1, value.getUTCDate());
  }
  return (value ?? '').slice(0, 10);
}

/** A server day ("yyyy-MM-dd…" or the interceptor's Date) as "dd.MM.yyyy"; '' when it cannot be read. */
export function danishDate(value: string | Date | null | undefined): string {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(serverDate(value));
  return match ? `${match[3]}.${match[2]}.${match[1]}` : '';
}

const DANISH_MONTHS = ['jan.', 'feb.', 'mar.', 'apr.', 'maj', 'jun.', 'jul.', 'aug.', 'sep.', 'okt.', 'nov.', 'dec.'];

/**
 * A moment as Skallen writes it: "30. dec. 2026 kl. 18.40" (browser time). The host's DateInterceptor reads a
 * zone-less server time as UTC, so a string without a zone is read as UTC too (a Date and its string agree). ''
 * when it cannot be read.
 */
export function danishDateTime(value: string | Date | null | undefined): string {
  if (value == null || value === '') {
    return '';
  }
  const date = value instanceof Date ? value : new Date(/(Z|[+-]\d{2}:?\d{2})$/i.test(value) ? value : `${value}Z`);
  if (Number.isNaN(date.getTime())) {
    return '';
  }
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getDate()}. ${DANISH_MONTHS[date.getMonth()]} ${date.getFullYear()} `
    + `kl. ${pad(date.getHours())}.${pad(date.getMinutes())}`;
}

/** The date a rollout starts as "yyyy-MM-dd", whether it arrives as text or as a Date the interceptor made. */
export function rolloutStartDate(value: string | Date | null | undefined): string {
  return serverDate(value);
}

/** A local date as "yyyy-MM-dd" (never toISOString: that is the UTC date, a day off near midnight). */
export function localDateString(date: Date): string {
  return formatDate(date.getFullYear(), date.getMonth() + 1, date.getDate());
}

/** The Monday after the given day (a Monday gives the one a week later): the dialog's default start date. */
export function nextMonday(today: Date): Date {
  const days = (8 - today.getDay()) % 7 || 7;
  return new Date(today.getFullYear(), today.getMonth(), today.getDate() + days);
}
