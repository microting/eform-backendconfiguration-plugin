import {describe, it, expect} from 'vitest';
import {ADHOC_PERIOD_PRESETS, AdhocPeriodValue, adhocPeriodRange, adhocTodayIn} from './adhoc-period.util';

const preset = (period: AdhocPeriodValue['period']): AdhocPeriodValue => ({period, periodFrom: null, periodTo: null});
const custom = (periodFrom: string | null, periodTo: string | null): AdhocPeriodValue => ({period: 'custom', periodFrom, periodTo});

describe('adhoc period util', () => {
  it('presets are in the mockup order', () => {
    expect(ADHOC_PERIOD_PRESETS).toEqual(['30', '60', '90', '6m', '12m', 'custom']);
  });

  it('todayIn_usesTheTenantZone_notTheBrowser', () => {
    const now = new Date('2026-12-08T23:30:00Z');
    expect(adhocTodayIn('Europe/Copenhagen', now)).toBe('2026-12-09');
    expect(adhocTodayIn('America/New_York', now)).toBe('2026-12-08');
    expect(adhocTodayIn('Mars/Base', now)).toBe('2026-12-09');
    expect(adhocTodayIn(null, now)).toBe('2026-12-09');
    expect(adhocTodayIn('', now)).toBe('2026-12-09');
  });

  it('range_dayPresets_includeToday', () => {
    expect(adhocPeriodRange(preset('90'), '2026-12-08')).toEqual({from: '2026-09-10', to: '2026-12-08'});
    expect(adhocPeriodRange(preset('30'), '2026-12-08')).toEqual({from: '2026-11-09', to: '2026-12-08'});
    expect(adhocPeriodRange(preset('60'), '2026-12-08')).toEqual({from: '2026-10-10', to: '2026-12-08'});
  });

  it('range_dayPresets_crossTheSummerTimeChange', () => {
    // 2026-03-29 is the EU switch to summer time: still whole days.
    expect(adhocPeriodRange(preset('30'), '2026-04-10')).toEqual({from: '2026-03-12', to: '2026-04-10'});
  });

  it('range_monthPresets_clampToMonthEnd', () => {
    expect(adhocPeriodRange(preset('6m'), '2026-12-08')).toEqual({from: '2026-06-08', to: '2026-12-08'});
    expect(adhocPeriodRange(preset('12m'), '2026-12-08')).toEqual({from: '2025-12-08', to: '2026-12-08'});
    expect(adhocPeriodRange(preset('6m'), '2026-03-31')).toEqual({from: '2025-09-30', to: '2026-03-31'});
  });

  it('range_custom_missingSideUsesTheOther_reversedIsSwapped_emptyIsToday', () => {
    expect(adhocPeriodRange(custom('2026-01-01', '2026-06-30'), '2026-12-08')).toEqual({from: '2026-01-01', to: '2026-06-30'});
    expect(adhocPeriodRange(custom('2026-02-03', null), '2026-12-08')).toEqual({from: '2026-02-03', to: '2026-02-03'});
    expect(adhocPeriodRange(custom(null, '2026-02-03'), '2026-12-08')).toEqual({from: '2026-02-03', to: '2026-02-03'});
    expect(adhocPeriodRange(custom('2026-06-30', '2026-01-01'), '2026-12-08')).toEqual({from: '2026-01-01', to: '2026-06-30'});
    expect(adhocPeriodRange(custom(null, null), '2026-12-08')).toEqual({from: '2026-12-08', to: '2026-12-08'});
  });
});
