import {describe, it, expect} from 'vitest';
import {ADHOC_KPI_TARGET, adhocKpiRange, adhocOnTime} from './adhoc-kpi.util';

describe('adhocKpiRange', () => {
  it('window is 8 ISO weeks ending today', () => {
    expect(adhocKpiRange('2026-12-10')).toEqual({from: '2026-10-19', to: '2026-12-10'}); // Thursday
    expect(adhocKpiRange('2026-12-13')).toEqual({from: '2026-10-19', to: '2026-12-13'}); // Sunday: same ISO week
    expect(adhocKpiRange('2026-12-14')).toEqual({from: '2026-10-26', to: '2026-12-14'}); // Monday: next week
    expect(adhocKpiRange('2027-01-03')).toEqual({from: '2026-11-09', to: '2027-01-03'}); // Sunday of ISO week 2026-W53
  });
});

describe('adhocOnTime', () => {
  const w = (isoWeek: number, doneWithDeadline: number, doneOnTime: number) =>
    ({isoYear: 2026, isoWeek, doneWithDeadline, doneOnTime});

  it('the target is 85', () => {
    expect(ADHOC_KPI_TARGET).toBe(85);
  });

  it('takes the last week with deadline completions, floors, compares the exact ratio', () => {
    expect(adhocOnTime([w(48, 13, 11), w(49, 0, 0)])).toEqual({percent: 84, isoWeek: 48, belowTarget: true});
    expect(adhocOnTime([w(48, 0, 0), w(49, 7, 6)])).toEqual({percent: 85, isoWeek: 49, belowTarget: false});
    expect(adhocOnTime([w(49, 4, 4)])).toEqual({percent: 100, isoWeek: 49, belowTarget: false});
    expect(adhocOnTime([w(49, 0, 0)])).toEqual({percent: null, isoWeek: null, belowTarget: false});
    expect(adhocOnTime([])).toEqual({percent: null, isoWeek: null, belowTarget: false});
    expect(adhocOnTime(null)).toEqual({percent: null, isoWeek: null, belowTarget: false});
    expect(adhocOnTime(undefined)).toEqual({percent: null, isoWeek: null, belowTarget: false});
  });

  it('exactly 85 % is on target', () => {
    expect(adhocOnTime([w(49, 20, 17)])).toEqual({percent: 85, isoWeek: 49, belowTarget: false});
  });
});
