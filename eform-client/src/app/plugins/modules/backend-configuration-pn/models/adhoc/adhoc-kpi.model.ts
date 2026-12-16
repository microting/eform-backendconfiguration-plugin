/** D3: the module status the server derives from the open counts (lowercase, the `me.role` convention). */
export type AdhocModuleStatus = 'requiresAction' | 'followUp' | 'ok';

/** D2: one ISO week (tenant zone) of completions that had a deadline, and how many of them were on time. */
export interface AdhocKpiWeekModel {
  isoYear: number;
  isoWeek: number;
  doneWithDeadline: number;
  doneOnTime: number;
}

/**
 * `GET adhoc/kpis` (spec §16, D1-D4). Counts are scoped to what the caller may see; `onTimeRate` lists every ISO week
 * in [from, to] in ascending order, with zeros for empty weeks.
 */
export interface AdhocKpisModel {
  open: number;
  urgentOpen: number;
  overdueOpen: number;
  doneInPeriod: number;
  doneLast7Days: number;
  onTimeRate: AdhocKpiWeekModel[];
  moduleStatus: AdhocModuleStatus;
}

/** The query: tenant-local, inclusive `yyyy-MM-dd` dates; `propertyId` null means all properties. */
export interface AdhocKpiQuery {
  from: string;
  to: string;
  propertyId: number | null;
}
