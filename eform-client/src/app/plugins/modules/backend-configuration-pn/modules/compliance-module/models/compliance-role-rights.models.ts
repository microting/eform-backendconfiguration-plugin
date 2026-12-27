import {
  WorkerFunctionChange,
  WorkerFunctionsApplyResult,
  WritableWorkerFunction,
} from './compliance-worker-functions.models';

/** "Rolle-rettigheder" (R17a): the answer of GET compliance-module/role-rights/preview. */
export interface RoleRightsPreviewModel {
  enabled: boolean;
  workers: RoleRightsPreviewWorker[];
  /** R17b: the workers with a role who keep a right their standard does not give (it becomes their own choice). */
  keepCount?: number;
}

export interface RoleRightsPreviewWorker {
  siteId: number;
  firstName: string;
  lastName: string;
  roleName?: string | null;
  properties: string[];
  /** Gain keys: appLeader (RoleRightsGains in C#), or a function the role standard adds (R17b). */
  gains: string[];
  /** R17b: the standard's functions that cannot be given now; they stay as they are. */
  refused?: RoleRightsRefusal[];
}

/** A function the role standard would change that is refused, with the reason as shown. */
export interface RoleRightsRefusal {
  fn: WritableWorkerFunction;
  message: string;
}

/** R17b: the answer of PUT role-rights (what turning on wrote and refused). */
export interface RoleStandardsSyncResult {
  applied: WorkerFunctionChange[];
  refused: WorkerFunctionsApplyResult['refused'];
}

/** R17b: the answer of GET role-rights/role-change (the Redigér dialog's note). */
export interface RoleChangePreviewModel {
  changes: WorkerFunctionChange[];
  refused: RoleRightsRefusal[];
}

/** The functions' names, as the matrix and the approve dialog write them. */
export const ROLE_STANDARD_FUNCTION_LABELS: Record<WritableWorkerFunction, string> =
  {adhoc: 'Adhoc', archive: 'Arkiv', chemical: 'Kemi'};

/** A function's name as the page writes it. */
export function roleStandardFunctionLabel(fn: WritableWorkerFunction): string {
  return ROLE_STANDARD_FUNCTION_LABELS[fn] ?? fn;
}

/** The wording of each gain key: a role leader is a leader in the app only (the web stays tick-only). */
export const ROLE_RIGHTS_GAIN_TEXT: Record<string, string> = {
  appLeader: 'Compliance role rights: becomes leader in the app',
  adhoc: 'Compliance role rights: gets Adhoc (role standard)',
  archive: 'Compliance role rights: gets Arkiv (role standard)',
  chemical: 'Compliance role rights: gets Kemi (role standard)',
};
