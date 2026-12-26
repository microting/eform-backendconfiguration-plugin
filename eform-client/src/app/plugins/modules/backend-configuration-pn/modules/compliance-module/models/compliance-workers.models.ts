/**
 * TypeScript mirrors of the new Medarbejdere view's API (Infrastructure/Models/ComplianceWorkers/ComplianceWorkerModels.cs),
 * camelCase as the host serialises them. Dates are DateOnly, "yyyy-MM-dd" (the host's date interceptor leaves them as
 * text: they carry no time).
 */

export type WorkerTab = 'active' | 'resigned';

export interface WorkerRefModel {
  id: number;
  name: string;
}

export interface WorkerPropertyRefModel {
  id: number;
  name: string;
  /** The property's town; null when it has none. */
  city?: string | null;
}

export interface WorkerListRow {
  siteId: number;
  firstName: string;
  lastName: string;
  /** Unique initials ("MLU"); null only until the profile is written. */
  initials?: string | null;
  /** The photo's file name (N7), or null without one; the cache key of GET workers/{siteId}/photo. */
  photoKey?: string | null;
  employeeNo: string;
  roleId?: number | null;
  roleName?: string | null;
  phone: string;
  email: string;
  timeRegistrationEnabled: boolean;
  tags: WorkerRefModel[];
  properties: WorkerPropertyRefModel[];
  /** "Funktioner n af 6". */
  functionsOn: number;
  functionsTotal: number;
  languageCode: string;
  hireDate?: string | null;
  /** No "Ansættelsesdato" yet (a worker made on the old page): Redigér shows a warning. */
  hireDateMissing: boolean;
  /** 4 or 12; null when none is set. */
  referencePeriodMonths?: number | null;
  resignedAt?: string | null;
  resignReason?: WorkerResignReason | null;
  resignReasonText?: string | null;
}

export interface WorkerListModel {
  rows: WorkerListRow[];
  activeCount: number;
  resignedCount: number;
}

export interface WorkerListRequest {
  tab: WorkerTab;
  search?: string | null;
  roleId?: number | null;
  tagId?: number | null;
  propertyId?: number | null;
}

export interface WorkerSaveModel {
  firstName: string;
  lastName: string;
  employeeNo: string;
  phoneNumber: string;
  email: string;
  languageCode: string;
  roleId: number | null;
  hireDate: string | null;
  referencePeriodMonths: WorkerReferencePeriod | null;
  propertyIds: number[];
  tagIds: number[];
}

/** "Vælg fil" (N7): the stored photo's file name. */
export interface WorkerPhotoModel {
  photoKey: string | null;
}

export interface WorkerSaveResultModel {
  siteId: number;
  initials?: string | null;
  /** Localised notes the save wants the user to read (the worker was saved). */
  warnings: string[];
}

/** WorkerResignReason.cs: the stored numbers are the contract. */
export enum WorkerResignReason {
  OwnRequest = 1,
  Dismissed = 2,
  SeasonEnded = 3,
  Retired = 4,
  Other = 5,
}

export interface WorkerResignModel {
  resignedAt: string;
  reason: WorkerResignReason | null;
  /** Only with Other, at most RESIGN_REASON_TEXT_MAX_LENGTH characters. */
  reasonText: string | null;
}

export interface WorkerRoleModel {
  id: number;
  key: string;
  name: string;
  sortOrder: number;
  isLeader: boolean;
}

export type WorkerReferencePeriod = 4 | 12;

export function isReferencePeriod(months: number | null | undefined): months is WorkerReferencePeriod {
  return months === 4 || months === 12;
}

export const RESIGN_REASON_TEXT_MAX_LENGTH = 250;

/** The role a new worker starts with ("Medarbejder"). */
export const DEFAULT_ROLE_KEY = 'employee';

/** "Årsag (valgfri)", in Skallen's order. */
export const RESIGN_REASON_OPTIONS: {reason: WorkerResignReason; label: string}[] = [
  {reason: WorkerResignReason.OwnRequest, label: 'Compliance workers: Resigned at own request'},
  {reason: WorkerResignReason.Dismissed, label: 'Compliance workers: Dismissed'},
  {reason: WorkerResignReason.SeasonEnded, label: 'Compliance workers: Seasonal employment ended'},
  {reason: WorkerResignReason.Retired, label: 'Compliance workers: Retirement'},
  {reason: WorkerResignReason.Other, label: 'Compliance workers: Other'},
];

/** The label key of a stored reason; null for none or an unknown number. */
export function resignReasonLabel(reason: WorkerResignReason | null | undefined): string | null {
  return RESIGN_REASON_OPTIONS.find(o => o.reason === reason)?.label ?? null;
}

/** A town and how many of the worker's properties lie in it. */
export interface TownCount {
  town: string;
  count: number;
}

/**
 * The worker's properties grouped by town, most properties first, then by town name: "Grindsted 3 · Vejen 1". A
 * property without a town counts under its own name.
 */
export function propertyTowns(properties: WorkerPropertyRefModel[]): TownCount[] {
  const counts = new Map<string, number>();
  for (const property of properties) {
    const town = property.city?.trim() || property.name;
    counts.set(town, (counts.get(town) ?? 0) + 1);
  }
  return [...counts.entries()]
    .map(([town, count]) => ({town, count}))
    .sort((a, b) => b.count - a.count || a.town.localeCompare(b.town, 'da'));
}

/** The "Ejendomme" cell: "Grindsted 3 · Vejen 1"; empty for none. */
export function propertyTownsText(properties: WorkerPropertyRefModel[]): string {
  return propertyTowns(properties).map(t => `${t.town} ${t.count}`).join(' · ');
}

/** The cell's tooltip: the property names, by name. */
export function propertyNamesText(properties: WorkerPropertyRefModel[]): string {
  return properties.map(p => p.name).sort((a, b) => a.localeCompare(b, 'da')).join(', ');
}

/** A DateOnly's year, month and day, or null for none. */
function dateParts(date: string | null | undefined): {year: string; month: string; day: string} | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(date ?? '');
  return match ? {year: match[1], month: match[2], day: match[3]} : null;
}

/** "Ansat": the hire month as "MM-YYYY"; "—" for none. */
export function hireMonthText(hireDate: string | null | undefined): string {
  const parts = dateParts(hireDate);
  return parts ? `${parts.month}-${parts.year}` : '—';
}

/** A DateOnly as "dd-MM-yyyy"; "—" for none. */
export function dayText(date: string | null | undefined): string {
  const parts = dateParts(date);
  return parts ? `${parts.day}-${parts.month}-${parts.year}` : '—';
}

/** "48 t": "4 m" / "12 m"; "—" for none. */
export function referencePeriodText(months: number | null | undefined): string {
  return isReferencePeriod(months) ? `${months} m` : '—';
}

/** The groups cell: the first two names, then "+n" for the rest. */
export function groupsSummary(tags: WorkerRefModel[]): {names: string[]; more: number} {
  return {names: tags.slice(0, 2).map(t => t.name), more: Math.max(0, tags.length - 2)};
}

export function workerFullName(row: Pick<WorkerListRow, 'firstName' | 'lastName'>): string {
  return `${row.firstName} ${row.lastName}`.trim();
}
