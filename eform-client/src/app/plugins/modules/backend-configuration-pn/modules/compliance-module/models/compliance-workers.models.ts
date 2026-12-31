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
  /** The functions that are on (ids of WORKER_FUNCTION_COLUMNS); absent from an older server, which shows no icons. */
  functions?: string[];
  /** "n af 6 · standard": the Rolle-rettigheder switch is on and the worker has the role's standard (no own choice). */
  followsRoleStandard?: boolean;
  /** The worker's login avatar (profile picture or Gravatar); null without a login: the default Gravatar is shown. */
  avatarUrl?: string | null;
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
  /** "Sprog": the SDK language code ("uk-UA"). */
  languageCode?: string | null;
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
  /** R10: who takes over each gap the save leaves; sent only after the coverage refusal. */
  takeovers?: WorkerTakeoverModel[];
  /** R10: "Gem uden at tildele" (or Miljøteam rows left empty). */
  skipMiljoeteam?: boolean;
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
  /** R10: set only on the coverage refusal (success false, no message). */
  coverage?: WorkerCoverageModel | null;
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
  /** R10: who takes over each gap the resignation leaves; sent only after the coverage refusal. */
  takeovers?: WorkerTakeoverModel[];
  /** R10: "Ophør uden at tildele" (or Miljøteam rows left empty). */
  skipMiljoeteam?: boolean;
}

/** R10: the answer of Ophør; `coverage` is set only on the coverage refusal. */
export interface WorkerResignResultModel {
  coverage?: WorkerCoverageModel | null;
}

/** R10: one gap taken over. */
export interface WorkerTakeoverModel {
  propertyId: number;
  tagId: number;
  successorSiteId: number;
}

export type WorkerCoverageGapKind = 'required' | 'miljoeteam';

/** R10: a group on a property that nobody covers after the change. */
export interface WorkerCoverageGapModel {
  propertyId: number;
  propertyName: string;
  tagId: number;
  tagName: string;
  kind: WorkerCoverageGapKind;
  /** Open controls, old-calendar group tasks and open Adhoc group tasks. */
  openCount: number;
  /** Rollouts that use the group on the property. */
  rollouts: number;
}

export interface WorkerCoverageCandidateModel {
  siteId: number;
  name: string;
  roleName?: string | null;
  propertyIds: number[];
}

/** R10: the gaps a change leaves, and the active workers (sorted by name) who can take them over. */
export interface WorkerCoverageModel {
  gaps: WorkerCoverageGapModel[];
  candidates: WorkerCoverageCandidateModel[];
}

/** The takeover step's answer: the chosen successors, and whether Miljøteam rows may stay without one. */
export interface WorkerTakeoverChoice {
  takeovers: WorkerTakeoverModel[];
  skipMiljoeteam: boolean;
}

/** A dialog that shows the takeover step on the coverage refusal and the server's reason on any other. */
export interface TakeoverHost {
  coverage: WorkerCoverageModel | null;
  error: string | null;
}

/** Shows the takeover step for the coverage refusal, else the reason (`errorText`, e.g. complianceErrorText). */
export function applyRefusal(host: TakeoverHost, error: unknown, errorText: (e: unknown) => string): void {
  host.coverage = refusalCoverage(error);
  if (!host.coverage) {
    host.error = errorText(error);
  }
}

/** The coverage of a refusal the server answered with the takeover step (success false, the model's coverage). */
export function refusalCoverage(error: unknown): WorkerCoverageModel | null {
  const coverage = (error as {model?: {coverage?: WorkerCoverageModel | null} | null} | null)?.model?.coverage;
  return coverage?.gaps?.length ? coverage : null;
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

/** A language the app offers ("Sprog i appen"): the SDK code and a translation key (or name) for its label. */
export interface WorkerLanguageOption {
  languageCode: string;
  name: string;
}

/** Skallen's "Sprog i appen": Dansk, Engelsk and Ukrainsk, offered whether or not the language is active. */
export const APP_LANGUAGES: readonly WorkerLanguageOption[] = [
  {languageCode: 'da', name: 'Compliance workers: Danish'},
  {languageCode: 'en-US', name: 'Compliance workers: English'},
  {languageCode: 'uk-UA', name: 'Compliance workers: Ukrainian'},
];

/** The short code shown in the chip and the dialog: "uk-UA" → "uk". */
export function languageShortCode(code: string | null | undefined): string {
  return (code ?? '').split('-')[0].toLowerCase();
}

/**
 * The languages of the dialog and the Sprog filter: Skallen's three first, then the other active languages, then
 * `current` when it is none of them (a worker keeps the language it has).
 */
export function workerLanguageOptions(active: WorkerLanguageOption[], current?: string | null): WorkerLanguageOption[] {
  const isAppLanguage = (l: WorkerLanguageOption) => APP_LANGUAGES.some(a => a.languageCode === l.languageCode);
  const options = [...APP_LANGUAGES, ...active.filter(l => !isAppLanguage(l))];
  if (current && !options.some(o => o.languageCode === current)) {
    options.push({languageCode: current, name: current});
  }
  return options;
}

/** The label (a translation key or a name) of a language code; the code itself when it is unknown. */
export function languageLabel(options: WorkerLanguageOption[], code: string): string {
  return options.find(o => o.languageCode === code)?.name ?? code;
}

/** "Adgang til ejendomme": the properties of one town ("Uden by" when `town` is null). */
export interface PropertyTownGroup {
  town: string | null;
  properties: WorkerPropertyRefModel[];
}

/**
 * The property picker: the properties whose name or town contains `search`, grouped by town in Danish order, the
 * properties without a town last; each group keeps the given order.
 */
export function propertyTownGroups(properties: WorkerPropertyRefModel[], search = ''): PropertyTownGroup[] {
  const term = search.trim().toLocaleLowerCase();
  const groups = new Map<string | null, WorkerPropertyRefModel[]>();
  for (const property of properties) {
    const town = property.city?.trim() || null;
    if (term && !property.name.toLocaleLowerCase().includes(term) && !town?.toLocaleLowerCase().includes(term)) {
      continue;
    }
    const list = groups.get(town) ?? [];
    list.push(property);
    groups.set(town, list);
  }
  return Array.from(groups, ([town, list]) => ({town, properties: list})).sort(byTownNoTownLast);
}

function byTownNoTownLast(a: PropertyTownGroup, b: PropertyTownGroup): number {
  if (a.town === null) {
    return b.town === null ? 0 : 1;
  }
  if (b.town === null) {
    return -1;
  }
  return a.town.localeCompare(b.town, 'da');
}

/** A town and how many of the worker's properties lie in it; `town` is null for those without one ("Uden by"). */
export interface TownCount {
  town: string | null;
  count: number;
}

/** The worker's properties grouped by town, most properties first, then by town name; "Uden by" last. */
export function propertyTowns(properties: WorkerPropertyRefModel[]): TownCount[] {
  const counts = new Map<string | null, number>();
  for (const property of properties) {
    const town = property.city?.trim() || null;
    counts.set(town, (counts.get(town) ?? 0) + 1);
  }
  return [...counts.entries()]
    .map(([town, count]) => ({town, count}))
    .sort(byCountNoTownLast);
}

/** Most properties first, then by town in Danish order; "Uden by" last. */
function byCountNoTownLast(a: TownCount, b: TownCount): number {
  if (a.town === null || b.town === null) {
    return (a.town === null ? 1 : 0) - (b.town === null ? 1 : 0);
  }
  return b.count - a.count || a.town.localeCompare(b.town, 'da');
}

/**
 * The "Ejendomme" cell (MM-1): none; one property by its name; several grouped by town ("Vejen 2 · Uden by 1"), or
 * only their count when none of them has a town.
 */
export type WorkerPropertiesCell =
  | {kind: 'none'}
  | {kind: 'one'; name: string}
  | {kind: 'count'; count: number}
  | {kind: 'towns'; towns: TownCount[]};

export function workerPropertiesCell(properties: WorkerPropertyRefModel[]): WorkerPropertiesCell {
  if (!properties.length) {
    return {kind: 'none'};
  }
  if (properties.length === 1) {
    return {kind: 'one', name: properties[0].name};
  }
  const towns = propertyTowns(properties);
  return towns.length === 1 && towns[0].town === null
    ? {kind: 'count', count: properties.length}
    : {kind: 'towns', towns};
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

/** "48 t": the chip of a reference period, 4 m green and 12 m amber; null for none (plain "—"). */
export function referencePeriodTag(months: number | null | undefined): 'tag-green' | 'tag-amber' | null {
  if (!isReferencePeriod(months)) {
    return null;
  }
  return months === 4 ? 'tag-green' : 'tag-amber';
}

/** The groups cell: the first two names, then "+n" for the rest. */
export function groupsSummary(tags: WorkerRefModel[]): {names: string[]; more: number} {
  return {names: tags.slice(0, 2).map(t => t.name), more: Math.max(0, tags.length - 2)};
}

/**
 * The avatar's and the sub-line's initials: the worker's own, else the first letters of the first and last name (a
 * worker made on the old page has none until its first save here).
 */
export function workerInitials(row: Pick<WorkerListRow, 'initials' | 'firstName' | 'lastName'>): string {
  if (row.initials) {
    return row.initials;
  }
  return [row.firstName, row.lastName].map(n => n.trim().charAt(0)).join('').toLocaleUpperCase('da');
}

export function workerFullName(row: Pick<WorkerListRow, 'firstName' | 'lastName'>): string {
  return `${row.firstName} ${row.lastName}`.trim();
}

/** R13: the bulk "Tildel" calls; Fjern ("remove") is for groups only. */
export type WorkerBulkKind = 'properties' | 'groups' | 'language';
export type WorkerBulkMode = 'add' | 'replace' | 'remove';

export interface WorkerBulkPropertiesModel {
  siteIds: number[];
  propertyIds: number[];
  mode: 'add' | 'replace';
  takeovers?: WorkerTakeoverModel[];
  skipMiljoeteam?: boolean;
}

export interface WorkerBulkGroupsModel {
  siteIds: number[];
  tagIds: number[];
  mode: WorkerBulkMode;
  takeovers?: WorkerTakeoverModel[];
  skipMiljoeteam?: boolean;
}

export interface WorkerBulkLanguageModel {
  siteIds: number[];
  languageCode: string;
}

export interface WorkerBulkWorkerResultModel {
  siteId: number;
  name: string;
  success: boolean;
  /** The localised refusal, or a note on success. */
  message?: string | null;
}

/** R13: one result per worker; `coverage` is set only on the coverage refusal (success false, no message). */
export interface WorkerBulkResultModel {
  results: WorkerBulkWorkerResultModel[];
  coverage?: WorkerCoverageModel | null;
}

/** Skallen's list of names: the first ten, then "og ‹n› mere" (the rest as a count for the caller to translate). */
export function namesPreview(names: string[], shown = 10): {names: string; more: number} {
  return {names: names.slice(0, shown).join(', '), more: Math.max(0, names.length - shown)};
}

/** N6 "Importér medarbejdere": a row's status (Klar / Fejl / Findes allerede). */
export type WorkerImportStatus = 'ok' | 'error' | 'exists';

export interface WorkerImportIssueModel {
  /** An Opret refusal key (ComplianceWorker…) or an import code (GroupNotFound, …). */
  code: string;
  kind: 'error' | 'warning';
  /** Already localised by the server. */
  message: string;
  /** The name the issue is about (the unknown group, role, property, …). */
  value?: string | null;
}

export interface WorkerImportRowModel {
  rowNumber: number;
  status: WorkerImportStatus;
  firstName: string;
  lastName: string;
  phone: string;
  email: string;
  employeeNo: string;
  hireDate?: string | null;
  roleName?: string | null;
  groups: string[];
  properties: string[];
  languageCode: string;
  referencePeriodMonths?: number | null;
  issues: WorkerImportIssueModel[];
}

/** N6 "Tjek rækker": every row of the file. Nothing is written. */
export interface WorkerImportPreviewModel {
  fileName: string;
  rows: WorkerImportRowModel[];
}

export type WorkerImportOutcome = 'imported' | 'skipped' | 'failed' | 'partial';

export interface WorkerImportRowResultModel {
  rowNumber: number;
  name: string;
  outcome: WorkerImportOutcome;
  siteId?: number | null;
  message?: string | null;
}

/** N6 "Færdig": what the commit did with every row. */
export interface WorkerImportResultModel {
  importedCount: number;
  results: WorkerImportRowResultModel[];
}

/** The issue code of a group name the file has and the tenant does not ("Opret ‹gruppe›"). */
export const IMPORT_GROUP_NOT_FOUND = 'GroupNotFound';

/** "n klar", "n med fejl", "n findes allerede". */
export function importCounts(rows: WorkerImportRowModel[]): Record<WorkerImportStatus, number> {
  const counts: Record<WorkerImportStatus, number> = {ok: 0, error: 0, exists: 0};
  for (const row of rows) {
    counts[row.status]++;
  }
  return counts;
}

/** "Medarbejdergrupper, der ikke findes": each unknown name once, in the file's order, ignoring case. */
export function importUnknownGroups(rows: WorkerImportRowModel[]): string[] {
  const seen = new Set<string>();
  const names: string[] = [];
  for (const issue of rows.flatMap(r => r.issues)) {
    const name = issue.code === IMPORT_GROUP_NOT_FOUND ? issue.value?.trim() : null;
    const key = name?.toLocaleLowerCase();
    if (name && key && !seen.has(key)) {
      seen.add(key);
      names.push(name);
    }
  }
  return names;
}

/** A worker without a login gets Gravatar's default picture, as time planning's Planlægning. */
export const DEFAULT_WORKER_AVATAR = 'https://www.gravatar.com/avatar/?d=retro&s=32';
