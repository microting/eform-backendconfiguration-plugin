import {format, parseISO, startOfISOWeek, subWeeks} from 'date-fns';
import {AdhocKpiWeekModel} from '../../models';

/** D2's target: the share of deadline-bearing completions that were on time, in percent. */
export const ADHOC_KPI_TARGET = 85;

/** ISO weeks in the KPI window, the current one included. */
const ADHOC_KPI_WEEKS = 8;

/**
 * The KPI window (U4): from the Monday of `today`'s ISO week minus 7 weeks to `today`. `today` is the tenant's
 * `yyyy-MM-dd`; it is parsed as a bare local date, so the browser's zone never shifts it.
 */
export function adhocKpiRange(today: string): {from: string; to: string} {
  const monday = subWeeks(startOfISOWeek(parseISO(today)), ADHOC_KPI_WEEKS - 1);
  return {from: format(monday, 'yyyy-MM-dd'), to: today};
}

export interface AdhocOnTimeView {
  /** Floored percent of the latest week with deadline completions; null when no week has one. */
  percent: number | null;
  isoWeek: number | null;
  belowTarget: boolean;
}

/** D2 (U5): the last week with a deadline-bearing completion. */
export function adhocOnTime(weeks: AdhocKpiWeekModel[] | null | undefined): AdhocOnTimeView {
  // Array.prototype.findLast is ES2023; the host compiles against ES2022.
  const week = [...(weeks ?? [])].reverse().find(w => w.doneWithDeadline > 0);
  if (!week) {
    return {percent: null, isoWeek: null, belowTarget: false};
  }
  // The shown percent is floored, while "below target" compares the exact ratio (in integers). Since
  // floor(x) >= 85 implies x >= 85, a tile reading "85 %" is never amber; 84.6 % reads "84 %" and is amber.
  return {
    percent: Math.floor((week.doneOnTime * 100) / week.doneWithDeadline),
    isoWeek: week.isoWeek,
    belowTarget: week.doneOnTime * 100 < ADHOC_KPI_TARGET * week.doneWithDeadline,
  };
}
