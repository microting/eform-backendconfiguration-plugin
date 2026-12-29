import {workerFullName} from './compliance-workers.models';

/** "Medarbejdere › Opsætning" (R12): the answer of GET worker-functions. */
export interface WorkerFunctionsModel {
  draftScope: string;
  /** The Rolle-rettigheder switch (R17a); absent from an older server, which shows no toggle. */
  roleRightsEnabled?: boolean;
  rows: WorkerFunctionsRow[];
}

/** The functions a cell can change (M5); the others are read only. */
export type WritableWorkerFunction = 'adhoc' | 'archive' | 'chemical';

export const WRITABLE_WORKER_FUNCTIONS: readonly WritableWorkerFunction[] = ['adhoc', 'archive', 'chemical'];

export interface WorkerFunctionsRow {
  siteId: number;
  firstName: string;
  lastName: string;
  initials?: string | null;
  employeeNo: string;
  roleId?: number | null;
  roleName?: string | null;
  /** "Leder (fra rollen)": the switch is on, the role has IsLeader and the worker has no Leder tick (R17a). */
  roleLeader?: boolean;
  tagIds: number[];
  compliance: boolean;
  adhoc: boolean;
  archive: boolean;
  halebid: boolean;
  chemical: boolean;
  timeRegistration: boolean;
  /** Why a writable cell cannot be changed now (localised), or null. */
  locks: Partial<Record<WritableWorkerFunction, string | null>>;
  /** R17b: the role's standard functions, only while the switch is on and the role has one; else absent or null. */
  roleStandard?: WritableWorkerFunction[] | null;
  /** R17b: the functions that do not follow the standard (own choices); the others show "· standard". */
  ownChoice?: WritableWorkerFunction[];
}

/** One changed cell: the draft entry and the PUT's change are the same shape. */
export interface WorkerFunctionChange {
  siteId: number;
  fn: WritableWorkerFunction;
  value: boolean;
}

export interface WorkerFunctionsApplyResult {
  applied: number;
  refused: {siteId: number; fn: WritableWorkerFunction; reason: string; message: string}[];
}

/** How a column behaves: writable, read only (shown, not changed), or not in this version (one text over the rows). */
export type WorkerFunctionColumnMode = 'writable' | 'readOnly' | 'unavailable';

export interface WorkerFunctionColumn {
  id: string;
  /** Set on the writable columns only: the function the draft changes. */
  fn?: WritableWorkerFunction;
  label: string;
  icon: string;
  mode: WorkerFunctionColumnMode;
  /** Read only: the tooltip saying where it is set. Not available: the text over the rows. */
  note?: string;
  /** The row's value (read-only columns; a writable one shows the draft). */
  value?: (row: WorkerFunctionsRow) => boolean;
}

/** The columns, in Skallen's order (fn-data.js). */
export const WORKER_FUNCTION_COLUMNS: readonly WorkerFunctionColumn[] = [
  {id: 'compliance', label: 'Compliance', icon: 'fact_check', mode: 'readOnly',
    note: 'Compliance worker functions: Set by the groups in Kontroller', value: r => r.compliance},
  {id: 'adhoc', fn: 'adhoc', label: 'Adhoc', icon: 'bolt', mode: 'writable'},
  {id: 'archive', fn: 'archive', label: 'Arkiv', icon: 'folder', mode: 'writable'},
  {id: 'halebid', label: 'Halebid', icon: 'pets', mode: 'readOnly',
    note: 'Compliance worker functions: Follows Halebid on the property', value: r => r.halebid},
  {id: 'eboard', label: 'eBoard', icon: 'view_week', mode: 'unavailable', note: 'Compliance worker functions: coming later'},
  {id: 'chemical', fn: 'chemical', label: 'Kemi', icon: 'science', mode: 'writable'},
  {id: 'timeRegistration', label: 'Timeregistrering', icon: 'schedule', mode: 'readOnly',
    note: 'Compliance worker functions: Set under Edit worker', value: r => r.timeRegistration},
  {id: 'messages', label: 'Beskeder', icon: 'forum', mode: 'unavailable',
    note: 'Compliance worker functions: Not part of this version'},
  {id: 'equipment', label: 'Udstyr', icon: 'construction', mode: 'unavailable',
    note: 'Compliance worker functions: Not part of this version'},
];

export function workerFunctionsDraftStorageKey(scope: string): string {
  return `bcpn.compliance.worker-functions.draft.${scope}`;
}

/**
 * The "INI" of "INI · rolle" (MM-5): the profile's initials, else the first letter of the first and the last name
 * ("3 Skift" → "3S"); "—" without a name.
 */
export function workerSetupInitials(row: Pick<WorkerFunctionsRow, 'firstName' | 'lastName' | 'initials'>): string {
  if (row.initials) {
    return row.initials;
  }
  const letters = [row.firstName, row.lastName].map(name => (name ?? '').trim().charAt(0)).join('');
  return letters.toLocaleUpperCase('da') || '—';
}

/** Search on name, initials or employee number, ignoring case. */
export function matchesWorkerSearch(row: WorkerFunctionsRow, search: string): boolean {
  const needle = search.trim().toLocaleLowerCase('da');
  return !needle || [workerFullName(row), row.initials ?? '', row.employeeNo]
    .some(value => value.toLocaleLowerCase('da').includes(needle));
}

/**
 * R17b "· standard": the cell follows the role's standard. Unchanged, it does unless it is an own choice; in the draft,
 * it does when the draft value is the standard's (approving deletes the own choice).
 */
export function followsRoleStandard(row: WorkerFunctionsRow, fn: WritableWorkerFunction, value: boolean): boolean {
  if (!row.roleStandard) {
    return false;
  }
  return value === row[fn] ? !(row.ownChoice ?? []).includes(fn) : value === row.roleStandard.includes(fn);
}
