import {getISOWeek, subWeeks} from 'date-fns';
import {TailBiteLocationNode, TailBiteOverview, TailBiteOverviewOutbreak, TailBiteOverviewWeekCount} from '../../../../models';
import {toDateOnly} from '../../shared/tail-bite-dates';
import {TailBiteOutbreakListRow, outbreakRows} from '../tail-bite-outbreaks-page/tail-bite-outbreak-rows';

/** The period select: the last N ISO weeks, this week included (the server allows at most 53). */
export const OVERVIEW_PERIODS = [
  {weeks: 4, label: 'Last 4 weeks'},
  {weeks: 12, label: 'Last 12 weeks'},
  {weeks: 26, label: 'Last 26 weeks'},
  {weeks: 52, label: 'Last 52 weeks'},
];

/** The `from` of the last `weeks` weeks: a day in the first of them, which the server snaps to its Monday (`to` stays this week). */
export function overviewFrom(weeks: number, today: Date): string {
  return toDateOnly(subWeeks(today, weeks - 1));
}

/** The ISO week number of a week named by its Monday ("yyyy-MM-dd"). */
export function weekNumber(weekStart: string): number {
  const [y, m, d] = weekStart.split('-').map(Number);
  return getISOWeek(new Date(y, m - 1, d));
}

/** The bitten pigs from which a cell takes the darkest step (the legend's "8+"). */
export const HEAT_TOP = 8;

/** The heat map's five steps (the Overblik mockup's ramp): 0, 1–2, 3–4, 5–7 and HEAT_TOP+ bitten pigs. */
export function heatLevel(count: number): number {
  if (count <= 0) {
    return 0;
  }
  if (count <= 2) {
    return 1;
  }
  if (count <= 4) {
    return 2;
  }
  return count < HEAT_TOP ? 3 : 4;
}

/**
 * One colour per step, mixed from the host theme's tokens so the ramp follows light and dark mode: the empty-cell surface,
 * the warning colour fading in over the card surface, then warning turning into error.
 */
export const HEAT_COLORS: readonly string[] = [
  'var(--md-surface-variant)',
  'color-mix(in srgb, var(--warning) 35%, var(--md-surface-container))',
  'color-mix(in srgb, var(--warning) 70%, var(--md-surface-container))',
  'color-mix(in srgb, var(--warning) 55%, var(--error))',
  'var(--error)',
];

export interface TailBiteHeatCell {
  week: number;
  count: number;
  color: string;
}

/** A barn (depth 1) or section (depth 2) row of the heat map, in the server's tree order. */
export interface TailBiteHeatRow {
  locationId: number;
  name: string;
  depth: number;
  total: number;
  cells: TailBiteHeatCell[];
}

export function heatRows(overview: TailBiteOverview): TailBiteHeatRow[] {
  const weeks = overview.weeks.map((w) => weekNumber(w.weekStart));
  return overview.heat.map((r) => ({
    locationId: r.locationId,
    name: r.name,
    depth: r.depth,
    total: r.total,
    cells: r.weekly.map((count, i) => ({week: weeks[i], count, color: HEAT_COLORS[heatLevel(count)]})),
  }));
}

/** A week of "Bites per week": minor and severe stacked, each as a percentage of the busiest week's height. */
export interface TailBiteWeeklyBar {
  week: number;
  minor: number;
  severe: number;
  minorPercent: number;
  severePercent: number;
}

export function weeklyBars(weekly: TailBiteOverviewWeekCount[]): TailBiteWeeklyBar[] {
  const max = Math.max(0, ...weekly.map((w) => w.minor + w.severe));
  const percent = (n: number) => (max > 0 ? (100 * n) / max : 0);
  return weekly.map((w) => ({
    week: weekNumber(w.weekStart),
    minor: w.minor,
    severe: w.severe,
    minorPercent: percent(w.minor),
    severePercent: percent(w.severe),
  }));
}

/** The bitten pigs of the whole period; 0 shows the empty state instead of the heat map and the chart. */
export function periodTotal(overview: TailBiteOverview): number {
  return overview.weekly.reduce((sum, w) => sum + w.minor + w.severe, 0);
}

/** An open outbreak of the overview's list: the outbreak list's row with its bitten pigs and its oldest open follow-up. */
export interface TailBiteOverviewOutbreakRow extends TailBiteOutbreakListRow {
  bittenPigs: number;
  oldestOpenFollowUp: string | null;
}

export function overviewOutbreakRows(open: TailBiteOverviewOutbreak[], nodes: TailBiteLocationNode[]): TailBiteOverviewOutbreakRow[] {
  // outbreakRows maps one row per summary in order, so row i is open[i].
  return outbreakRows(open.map((o) => o.summary), nodes).map((row, i) => ({
    ...row,
    bittenPigs: open[i].summary.bittenPigs,
    oldestOpenFollowUp: open[i].oldestOpenFollowUp,
  }));
}
