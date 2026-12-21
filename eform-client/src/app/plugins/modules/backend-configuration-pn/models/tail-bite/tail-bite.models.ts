/**
 * Tail biting (halebid) web admin. Mirrors the C# records in
 * BackendConfiguration.Pn/Services/TailBite/TailBiteModels.cs and TailBiteWebModels.cs
 * as Newtonsoft writes them: camelCase, enums as numbers, DateTime as an ISO string.
 * Every server date is typed `string | Date`: the host app's DateInterceptor turns ISO date-time strings in a response
 * into Dates before this code sees them (see ServerDate and serverDay in modules/tail-bite/shared/tail-bite-dates.ts).
 */

/** TailBiteFactor in the base: the six risk-assessment factors, stored as codes. */
export enum TailBiteFactor {
  Water = 0,
  Feed = 1,
  ActivityMaterial = 2,
  Climate = 3,
  Health = 4,
  Management = 5,
}

/** TailBiteOccupancySource in the base. Only Manual is written in v1. */
export enum TailBiteOccupancySource {
  Manual = 0,
  Integration = 1,
}

export interface TailBitePropertyStatus {
  propertyId: number;
  name: string;
  enabled: boolean;
  /** The caller is a tail-bite manager of the property. Filled by my-properties only; the plugin-admin list leaves it false. */
  isManager: boolean;
}

/**
 * A worker on the property for the outbreak page: site id and name. A resigned worker is listed so a past responsible
 * person keeps a name, with `assignable` false: the pickers do not offer them.
 */
export interface TailBiteAssignableWorker {
  siteId: number;
  name: string;
  assignable: boolean;
}

/** One worker on a property. A worker can hold several PropertyWorker rows; the toggle sets all of them. */
export interface TailBiteWorker {
  siteId: number;
  name: string;
  isManager: boolean;
  propertyWorkerIds: number[];
}

/** Depth is the absolute distance from the root (root = 0). Removed nodes stay in the tree for history. */
export interface TailBiteLocationNode {
  id: number;
  parentId: number | null;
  name: string;
  sortOrder: number;
  qrCode: string;
  depth: number;
  removed: boolean;
  /** LocationModule values (the base's enum) of the other modules that use the area, in enum order; absent when none does. */
  alsoUsedIn?: number[];
}

export interface TailBiteActionType {
  id: number;
  code: string;
  name: string;
  sortOrder: number;
}

export interface TailBiteLocationTree {
  propertyId: number;
  treeVersion: number;
  locations: TailBiteLocationNode[];
  actionTypes: TailBiteActionType[];
}

/** The thresholds of a rule; at least one of minBittenPigs / minSevere is set. */
export interface TailBiteRuleSettings {
  minBittenPigs: number | null;
  minSevere: number | null;
  windowDays: number;
  countDepth: number;
}

export interface TailBiteRule extends TailBiteRuleSettings {
  id: number;
  locationId: number;
  version: number;
  updatedAt: string | Date | null;
}

export interface TailBiteRuleVersion extends TailBiteRuleSettings {
  version: number;
  locationId: number;
  changedAt: string | Date | null;
}

export interface TailBiteRuleInput extends TailBiteRuleSettings {
  locationId: number;
}

/** perSummingLocation: location id (as a JSON object key) -> outbreaks that would have opened there. */
export interface TailBiteRulePreview {
  outbreaksWouldOpen: number;
  perSummingLocation: {[locationId: string]: number};
}

export interface TailBiteOccupancy {
  locationId: number;
  pigCount: number;
  source: TailBiteOccupancySource;
  validFrom: string | Date;
}

/** The Outbreaks tab badge: the property's open outbreaks, and how many of them have no risk assessment yet. */
export interface TailBiteOpenOutbreakCount {
  open: number;
  withoutAssessment: number;
}

export interface TailBiteOutbreakSummary {
  id: number;
  locationId: number;
  openedAt: string | Date;
  assessed: boolean;
  openActions: number;
  closed: boolean;
  bittenPigs: number;
  severePigs: number;
}

export interface TailBiteFactorAnswers {
  water: boolean;
  feed: boolean;
  activityMaterial: boolean;
  climate: boolean;
  health: boolean;
  management: boolean;
}

export interface TailBiteOutbreakAction {
  id: number;
  factor: TailBiteFactor;
  description: string;
  responsibleSiteId: number;
  followUpDate: string | Date;
  doneAt: string | Date | null;
  withdrawnAt: string | Date | null;
}

export interface TailBiteOutbreakDetail {
  summary: TailBiteOutbreakSummary;
  ruleId: number;
  ruleVersion: number;
  registrationIds: number[];
  answers: TailBiteFactorAnswers | null;
  actions: TailBiteOutbreakAction[];
}

export interface TailBiteOutbreakRegistrationRow {
  registrationId: number;
  rowId: number;
  locationId: number;
  effectiveAt: string | Date;
  minor: number;
  severe: number;
  actionTypeIds: number[];
  siteId: number;
  siteName: string;
  cancelled: boolean;
  cancelReason: string | null;
  photoCount: number;
}

/** An action type a registration names; deleted types included, since a registration keeps its links to them. */
export interface TailBiteActionTypeName {
  id: number;
  name: string;
}

/** A photo a barn worker took with a registration; its bytes come from BackendConfigurationPnTailBiteService.getPhotoBlob. */
export interface TailBitePhotoRef {
  photoUuid: string;
  registrationId: number;
}

export interface TailBiteOutbreakRegistrations {
  propertyId: number;
  rows: TailBiteOutbreakRegistrationRow[];
  /** Names for every action type the rows name (the tree lists live types only). */
  actionTypes: TailBiteActionTypeName[];
  /** The photos shown, oldest first within a registration; a cancelled registration has none. */
  photos: TailBitePhotoRef[];
}

/** The registrations tab's filter. from/to are Copenhagen calendar days ("yyyy-MM-dd"), both included. */
export interface TailBiteRegistrationListQuery {
  from: string;
  to: string;
  locationId: number | null;
  includeCancelled: boolean;
  page: number;
  pageSize: number;
}

export interface TailBiteRegistrationListPen {
  locationId: number;
  minor: number;
  severe: number;
}

/** One registration of the registrations tab. `imported`: brought over from the old eForm, listed but never counted. */
export interface TailBiteRegistrationListItem {
  registrationId: number;
  effectiveAt: string | Date;
  siteId: number;
  siteName: string;
  comment: string | null;
  pens: TailBiteRegistrationListPen[];
  actionTypeIds: number[];
  photoCount: number;
  cancelled: boolean;
  cancelReason: string | null;
  imported: boolean;
  /** What the old form said, for an imported registration. */
  legacyRawText: string | null;
  outbreakIds: number[];
}

export interface TailBiteRegistrationList {
  /** Every match; `items` holds one page of them, newest first. */
  total: number;
  items: TailBiteRegistrationListItem[];
  actionTypes: TailBiteActionTypeName[];
  photos: TailBitePhotoRef[];
}

/** followUpDate is a date-only "yyyy-MM-dd" string, so the picked day never shifts across a UTC offset. */
export interface TailBiteNewAction {
  factor: TailBiteFactor;
  description: string;
  responsibleSiteId: number;
  followUpDate: string;
}

export interface TailBiteSaveAssessmentRequest {
  answers: TailBiteFactorAnswers;
  newActions: TailBiteNewAction[];
}

/** Display order, answer key and translation keys of every factor. */
export const TAIL_BITE_FACTORS: ReadonlyArray<{
  factor: TailBiteFactor;
  answerKey: keyof TailBiteFactorAnswers;
  label: string;
  question: string;
}> = [
  {factor: TailBiteFactor.Water, answerKey: 'water', label: 'Water supply',
    question: 'Are there problems with the water supply or the drinkers?'},
  {factor: TailBiteFactor.Feed, answerKey: 'feed', label: 'Feed and feeding',
    question: 'Has the feed changed, or are there problems with the feeding?'},
  {factor: TailBiteFactor.ActivityMaterial, answerKey: 'activityMaterial', label: 'Rooting and activity material',
    question: 'Is rooting or activity material missing?'},
  {factor: TailBiteFactor.Climate, answerKey: 'climate', label: 'Barn climate',
    question: 'Is there draught, too high a temperature or poor air?'},
  {factor: TailBiteFactor.Health, answerKey: 'health', label: 'Herd health',
    question: 'Is there disease or another health problem in the group?'},
  {factor: TailBiteFactor.Management, answerKey: 'management', label: 'Farm management',
    question: 'Have routines, stocking or staffing changed?'},
];

/** How many of the period's assessed outbreaks answered yes for one factor. */
export interface TailBiteFactorCount {
  factor: TailBiteFactor;
  yes: number;
}

/**
 * GET .../reports/factors ("What triggers outbreaks"): the outbreaks opened from `from` (UTC) to `to` (now). `factors` lists all
 * six, most yes answers first; an outbreak without a risk assessment is counted in notAssessed only.
 */
export interface TailBiteFactorReport {
  from: string;
  to: string;
  outbreaks: number;
  assessed: number;
  notAssessed: number;
  factors: TailBiteFactorCount[];
}

/**
 * One property's row of "Compare properties" (GET .../reports/compare). bitten = minor + severe of the counted rows registered
 * in the period; shareSevere is severe ÷ bitten (0..1), null without bites. per100PerWeek is the mean over the weeks of the
 * week's bitten pigs per 100 pigs (1 decimal), null with per100Missing true when any week has no pig count or 0 pigs.
 * medianDaysToClose is over the period's closed outbreaks (Copenhagen calendar days), null when none is closed.
 */
export interface TailBitePropertyComparison {
  propertyId: number;
  name: string;
  bitten: number;
  severe: number;
  shareSevere: number | null;
  per100PerWeek: number | null;
  per100Missing: boolean;
  outbreaks: number;
  medianDaysToClose: number | null;
}

/** "Compare properties": every property the caller manages; `weeks` are the week starts (UTC), oldest first. */
export interface TailBiteCompareReport {
  weeks: string[];
  properties: TailBitePropertyComparison[];
}

/** GET .../properties/{id}/overview (the Overview tab). Weeks are named by their Monday ("yyyy-MM-dd", Copenhagen). */
export interface TailBiteOverview {
  weeks: {weekStart: string}[];
  kpis: TailBiteOverviewKpis;
  /** Barns (depth 1) and their sections (depth 2) in tree order, bitten pigs per week of `weeks`. */
  heat: TailBiteOverviewHeatRow[];
  weekly: TailBiteOverviewWeekCount[];
  openOutbreaks: TailBiteOverviewOutbreak[];
}

export interface TailBiteOverviewKpis {
  last7: {minor: number; severe: number};
  /** Bitten pigs of the last 7 days per 100 pigs over the barns with a pig count; null when none has one. */
  per100Last7: {value: number | null; locationsWithCount: number; locationsTotal: number};
  openOutbreaks: {count: number; withoutAssessment: number};
  followUpsOverdue: {count: number; oldestFollowUpDate: string | null};
}

export interface TailBiteOverviewHeatRow {
  locationId: number;
  parentId: number | null;
  name: string;
  depth: number;
  weekly: number[];
  total: number;
  pigs: number | null;
}

export interface TailBiteOverviewWeekCount {
  weekStart: string;
  minor: number;
  severe: number;
}

export interface TailBiteOverviewOutbreak {
  summary: TailBiteOutbreakSummary;
  /** The earliest follow-up date ("yyyy-MM-dd") of its open actions. */
  oldestOpenFollowUp: string | null;
}

/**
 * One action type of "Which actions work": `used` counts the pen registrations that carried it in the period; `medianDays` is the
 * median of whole days from such a registration to the next bite in the same pen (null when none was bitten again); those never
 * bitten again are counted in `noNewBites` only. A deleted type keeps its name, flagged `deleted`.
 */
export interface TailBiteActionEffect {
  actionTypeId: number;
  name: string;
  deleted: boolean;
  used: number;
  medianDays: number | null;
  noNewBites: number;
}

/** GET .../reports/action-effect ("Which actions work"): the actions registered from `from` (UTC) to `to` (now), most used first. */
export interface TailBiteActionEffectReport {
  from: string;
  to: string;
  actions: TailBiteActionEffect[];
}
