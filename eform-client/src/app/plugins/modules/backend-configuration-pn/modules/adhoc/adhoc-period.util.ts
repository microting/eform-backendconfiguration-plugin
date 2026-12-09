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

const ISO_DAY = 'yyyy-MM-dd';

/** `now` as a calendar day (`yyyy-MM-dd`) in `timeZone`; an empty or unknown zone falls back to Europe/Copenhagen. */
export function adhocTodayIn(timeZone: string | null | undefined, now: Date): string {
  const dayIn = (zone: string) =>
    new Intl.DateTimeFormat('en-CA', {timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit'}).format(now);
  if (timeZone) {
    try {
      return dayIn(timeZone);
    } catch {
      // RangeError for a zone the browser does not know: use the default below.
    }
  }
  return dayIn(ADHOC_DEFAULT_TIME_ZONE);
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
  const start = value.period === '6m' || value.period === '12m'
    ? subMonths(day, value.period === '6m' ? 6 : 12)
    : subDays(day, Number(value.period) - 1);
  return {from: format(start, ISO_DAY), to: today};
}
