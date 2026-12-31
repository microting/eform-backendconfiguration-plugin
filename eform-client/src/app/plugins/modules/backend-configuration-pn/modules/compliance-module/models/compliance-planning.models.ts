/**
 * TypeScript mirrors of the "Planlægning" API (Infrastructure/Models/CompliancePlanning/CompliancePlanningModels.cs),
 * camelCase as the host serialises them. Enums travel as their numbers.
 */
import {serverDate} from './compliance-rollouts.models';

/** A row's start date (text or the interceptor's Date) as "06-01-2027", with no time zone shift; "—" for none. */
export function formatStartDate(value: string | Date | null): string {
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(serverDate(value));
  return match ? `${match[3]}-${match[2]}-${match[1]}` : '—';
}

/** CompliancePlanningModels.cs ControlPlanningAction. */
export enum ControlPlanningAction {
  Start = 1,
  Pause = 2,
  Resume = 3,
  Close = 4,
  ApplyPending = 5,
  ChangeGroup = 6,
  ChangeStartDate = 7,
  Recreate = 8,
}

/** CompliancePlanningModels.cs ControlEffectiveState: the link's state, unless today's task list changed the task. */
export enum ControlEffectiveState {
  NotStarted = 1,
  Running = 2,
  Paused = 3,
  Closed = 4,
  /** The link is Running and the task is inactive. */
  PausedOutside = 5,
  /** The link is NotStarted or Paused and the task is active. */
  RunningOutside = 6,
  /** The task is removed. */
  DeletedOutside = 7,
  /** The rollout's create of the task is still running or failed; "Kør igen" makes it, "Opret igen" is refused. */
  NotCreated = 8,
}

/** Microting.EformBackendConfigurationBase ControlChange: what the latest rollout run did to a control. */
export enum ControlChange {
  New = 1,
  Changed = 2,
  Unchanged = 3,
  LeftOut = 4,
}

/** The states that count as running / paused (a task started or paused outside Compliance counts too). */
export const RUNNING_STATES: ControlEffectiveState[] = [ControlEffectiveState.Running, ControlEffectiveState.RunningOutside];
export const PAUSED_STATES: ControlEffectiveState[] = [ControlEffectiveState.Paused, ControlEffectiveState.PausedOutside];

/** One control (its main task) as the tab lists it. */
export interface ControlPlanningRowModel {
  linkId: number;
  name: string;
  placeName: string | null;
  rhythmText: string;
  /**
   * The task's start date; null before it has one. The server sends "2027-01-06T00:00:00", which the host's
   * DateInterceptor turns into a Date: read it with serverDate.
   */
  startDate: string | Date | null;
  workerTagId: number;
  workerTagName: string;
  state: ControlEffectiveState;
  /** The server's Danish name of the state. */
  stateText: string;
  lastChange: ControlChange;
  /** "Hver uge → Hver måned" while a changed rhythm, group or name waits for "Anvend" (several joined by "; "). */
  pendingChangeText: string | null;
  /** Danish warnings from the server ("Gruppen har ingen medarbejdere på ejendommen", "Gruppen findes ikke længere"). */
  warnings: string[];
  ownPointsCount: number;
  ownPointsLinkId: number | null;
}

/** The controls of one property. */
export interface CompliancePlanningModel {
  controls: ControlPlanningRowModel[];
  /** Running or paused controls a rollout no longer wants ("Udeladt"); they wait for "Luk". */
  leftOut: ControlPlanningRowModel[];
}

export interface ControlPlanningActionModel {
  action: ControlPlanningAction;
  linkIds: number[];
  /** Start (optional) and ChangeStartDate: a plain local date, "yyyy-MM-dd"; today or later. */
  startDate?: string | null;
  /** ChangeGroup: a group with live members on the property. */
  workerTagId?: number | null;
}

/** What one action did to one control. */
export interface ControlActionResultModel {
  linkId: number;
  success: boolean;
  /** Danish, as the server words it. */
  message: string;
}

/** A property of a saved setup (CompliancePlanningSetupModels.cs PlanningSetupPropertyModel). */
export interface PlanningSetupPropertyModel {
  propertyId: number;
  propertyName: string;
  /** The setup's live controls on this property, and how many of them run or are paused (the property's card). */
  taskCount: number;
  notStartedCount: number;
  runningCount: number;
  pausedCount: number;
}

/** One saved setup in Planlægning (CompliancePlanningSetupModels.cs PlanningSetupModel, E2). */
export interface PlanningSetupModel {
  rolloutId: number;
  name: string;
  controlSetId: number;
  /** Microting's locked Miljøtilsyn control: listed first, shown with a lock. */
  isMiljoetilsyn: boolean;
  /** The control was deleted after it ran; the setup stays until it is deleted here. */
  controlRemoved: boolean;
  properties: PlanningSetupPropertyModel[];
  /** The live controls the setup made (not closed), over all its properties. */
  taskCount: number;
  ownPointsCount: number;
  notStartedCount: number;
  /** Controls with a start date and a group, in any state: the property page's "planlagt". */
  plannedCount: number;
  runningCount: number;
  pausedCount: number;
  runCount: number;
  /** "Senest gemt"; the server's date time, or the interceptor's Date. */
  savedAt: string | Date;
}
