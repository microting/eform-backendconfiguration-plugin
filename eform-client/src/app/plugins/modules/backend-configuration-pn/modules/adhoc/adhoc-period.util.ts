import {format, parseISO, subDays, subMonths} from 'date-fns';

/** The period chips of Udførte and Arkiverede (spec §18 Web 5): n days, 6/12 months, or a custom range. */
export type AdhocPeriodPreset = '30' | '60' | '90' | '6m' | '12m' | 'custom';

export const ADHOC_PERIOD_PRESETS: AdhocPeriodPreset[] = ['30', '60', '90', '6m', '12m', 'custom'];

export const ADHOC_DEFAULT_PERIOD: AdhocPeriodPreset = '90';

/** The zone "today" is taken in when `me.timeZone` is missing or unknown. */
export const ADHOC_DEFAULT_TIME_ZONE = 'Europe/Copenhagen';

/** Chip labels; the month keys spell out "6 måneder"/"12 måneder" (the bare '6 months' keys are the calendar's "6 mdr."). */
export const ADHOC_PERIOD_LABEL_KEYS: Record<AdhocPeriodPreset, string> = {
  '30': '30 days',
  '60': '60 days',
  '90': '90 days',
  '6m': '6 months period',
  '12m': '12 months period',
  custom: 'Custom period',
};

/** The stored period: the preset, plus the raw custom dates (ISO `yyyy-MM-dd`, only read for 'custom'). */
export interface AdhocPeriodValue {
  period: AdhocPeriodPreset;
  periodFrom: string | null;
  periodTo: string | null;
}

export interface AdhocPeriodRange {
  from: string;
  to: string;
}

/** A calendar day as `yyyy-MM-dd` (the wire and store format of the period dates). */
export function toIsoDay(date: Date): string {
  return format(date, 'yyyy-MM-dd');
}

/** Months back per month preset. */
const MONTHS_BY_PRESET: Partial<Record<AdhocPeriodPreset, number>> = {'6m': 6, '12m': 12};

/** One formatter per zone: `today` is read on every change detection. Null for a zone the browser does not know. */
const dayFormatters = new Map<string, Intl.DateTimeFormat | null>();

function dayFormatter(zone: string): Intl.DateTimeFormat | null {
  if (!dayFormatters.has(zone)) {
    let formatter: Intl.DateTimeFormat | null = null;
    try {
      formatter = new Intl.DateTimeFormat('en-CA', {timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit'});
    } catch {
      // RangeError for an unknown zone.
    }
    dayFormatters.set(zone, formatter);
  }
  return dayFormatters.get(zone);
}

/** `now` as a calendar day (`yyyy-MM-dd`) in `timeZone`; an empty or unknown zone falls back to Europe/Copenhagen. */
export function adhocTodayIn(timeZone: string | null | undefined, now: Date): string {
  const formatter = (timeZone && dayFormatter(timeZone)) || dayFormatter(ADHOC_DEFAULT_TIME_ZONE);
  return formatter.format(now);
}

/**
 * The inclusive day range of a period, ending on `today` (the tenant's day). Day presets count n days including
 * today; month presets go back the same day of the month, clamped to that month's last day. A custom range with one
 * side empty uses the other side for both, a reversed range is swapped, and an empty one is today to today.
 */
export function adhocPeriodRange(value: AdhocPeriodValue, today: string): AdhocPeriodRange {
  if (value.period === 'custom') {
    const from = value.periodFrom || value.periodTo || today;
    const to = value.periodTo || value.periodFrom || today;
    return from <= to ? {from, to} : {from: to, to: from};
  }
  const day = parseISO(today);
  const months = MONTHS_BY_PRESET[value.period];
  const start = months ? subMonths(day, months) : subDays(day, Number(value.period) - 1);
  return {from: toIsoDay(start), to: today};
}
