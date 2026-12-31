/**
 * The "Status" tab (p4s3): mirrors Infrastructure/Models/ComplianceStatus/ControlStatusModels.cs and
 * ControlRoundsModels.cs. Dates arrive as text or as the Date the interceptor made (see serverDate).
 */

/** The counts of one row. Percent is null while nothing has fallen due. */
export interface ControlStatusNumbers {
  done: number;
  due: number;
  percent: number | null;
  notDone: number;
  /** The done rounds the office registered ("Udført fra kontoret"); optional so a fixture without it reads as 0. */
  officeDone?: number;
  openFollowUps: number;
  controlPoints: number;
}

export interface ControlStatusSetRowModel {
  setId: number;
  name: string;
  isLocked: boolean;
  propertyCount: number;
  numbers: ControlStatusNumbers;
}

export interface ControlStatusSetModel extends ControlStatusSetRowModel {
  properties: ControlStatusPropertyModel[];
}

export interface ControlStatusPropertyModel {
  id: number;
  name: string;
  chr: string | null;
  numbers: ControlStatusNumbers;
  groups: ControlStatusGroupModel[];
}

export interface ControlStatusGroupModel {
  /** 0 = the control has no folder ("Uden kontrolområde"). */
  folderId: number;
  name: string;
  numbers: ControlStatusNumbers;
  /** Controls on the whole property, directly under the group. */
  controls: ControlStatusControlModel[];
  areas: ControlStatusAreaModel[];
}

export interface ControlStatusAreaModel {
  propertyLocationId: number | null;
  name: string;
  /** The set expects this kind of area but the property has none ("grey dashed"). */
  missing: boolean;
  numbers: ControlStatusNumbers;
  controls: ControlStatusControlModel[];
}

export interface ControlStatusControlModel {
  linkId: number;
  name: string;
  stateText: string;
  numbers: ControlStatusNumbers;
}

/** The side panel: one control's sub-controls and its rounds in the period, newest first. */
export interface ControlRoundsModel {
  linkId: number;
  controlName: string;
  propertyName: string;
  subControls: ControlSubControlModel[];
  rounds: ControlRoundModel[];
}

export interface ControlSubControlModel {
  fieldId: number;
  label: string;
}

export interface ControlRoundModel {
  complianceId: number;
  /** The round's deadline (the day it is planned for). */
  date: string | Date;
  /** The Compliance page's due rule: dated before today, or today and done. */
  due: boolean;
  done: boolean;
  doneDate: string | Date | null;
  workerInitials: string | null;
  /** "reg. af kontoret". Internal only. */
  registeredByOffice: boolean;
  registeredByName: string | null;
  deviations: ControlRoundDeviationModel[];
  /** "påmindelse <dato>". */
  remindOn: string | Date | null;
  /** The red "Ikke udført" chip may open "Udfør fra kontoret". */
  canRegister: boolean;
  /**
   * The office registered the round but a deviation's follow-up is not made yet, or (part 4b) a done round's app rule
   * follow-up is not made yet: "Opret opfølgninger igen". The server always sends it; optional so a round written before it existed reads as false.
   */
  followUpsPending?: boolean;
}

export interface ControlRoundDeviationModel {
  fieldId: number;
  fieldLabel: string;
  text: string | null;
  adhocTaskId: number | null;
  /** The follow-up task is still open. */
  open: boolean;
}

export type StatusTone = 'success' | 'warning' | 'error' | 'neutral';

/** Green at 95 % or more, yellow at 85-94 %, red under 85 %, neutral while nothing has fallen due. */
export function statusTone(percent: number | null | undefined): StatusTone {
  if (percent == null) {
    return 'neutral';
  }
  if (percent >= 95) {
    return 'success';
  }
  return percent >= 85 ? 'warning' : 'error';
}

/** The workspace badge of each tone (eform-client/src/scss/components/_workspace-utilities.scss). */
const TONE_BADGES: Record<StatusTone, string> = {
  success: 'badge-success',
  warning: 'badge-warning',
  error: 'badge-error',
  neutral: 'badge-neutral',
};

/** The badge class of a percentage's tone. */
export function toneBadge(percent: number | null | undefined): string {
  return TONE_BADGES[statusTone(percent)];
}

/** Where "Åbn i Adhoc" goes; the Adhoc page opens the task given as ?task=<id>. */
export const ADHOC_TASKS_URL = '/plugins/backend-configuration-pn/adhoc-tasks';

/** A percentage as shown ("97 %"), or a dash while nothing has fallen due. */
export function percentText(percent: number | null | undefined): string {
  return percent == null ? '–' : `${percent} %`;
}
