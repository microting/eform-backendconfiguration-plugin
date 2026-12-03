import {describe, it, expect} from 'vitest';
import {TailBiteLocationNode, TailBiteOverview, TailBiteOverviewOutbreak} from '../../../../models';
import {
  HEAT_COLORS,
  OVERVIEW_PERIODS,
  heatLevel,
  heatRows,
  overviewFrom,
  overviewOutbreakRows,
  periodTotal,
  weekNumber,
  weeklyBars,
} from './tail-bite-overview';

const overview = (overrides: Partial<TailBiteOverview> = {}): TailBiteOverview => ({
  weeks: [{weekStart: '2026-11-16'}, {weekStart: '2026-11-23'}, {weekStart: '2026-11-30'}],
  kpis: {
    last7: {minor: 4, severe: 1},
    per100Last7: {value: 1.4, locationsWithCount: 1, locationsTotal: 2},
    openOutbreaks: {count: 1, withoutAssessment: 1},
    followUpsOverdue: {count: 0, oldestFollowUpDate: null},
  },
  heat: [
    {locationId: 2, parentId: 1, name: 'Stald A', depth: 1, weekly: [0, 2, 8], total: 10, pigs: 360},
    {locationId: 3, parentId: 2, name: 'Sektion 4', depth: 2, weekly: [0, 2, 3], total: 5, pigs: 360},
  ],
  weekly: [
    {weekStart: '2026-11-16', minor: 0, severe: 0},
    {weekStart: '2026-11-23', minor: 2, severe: 0},
    {weekStart: '2026-11-30', minor: 6, severe: 2},
  ],
  openOutbreaks: [],
  ...overrides,
});

describe('overview period', () => {
  it('offers the last 4, 12, 26 and 52 weeks', () => {
    expect(OVERVIEW_PERIODS.map((p) => p.weeks)).toEqual([4, 12, 26, 52]);
  });

  it('asks from a day in the first week of the period (the server snaps it to the Monday)', () => {
    const today = new Date(2026, 11, 2); // Wednesday 2 December 2026
    expect(overviewFrom(12, today)).toBe('2026-09-16');
    expect(overviewFrom(4, today)).toBe('2026-11-11');
    expect(overviewFrom(1, today)).toBe('2026-12-02');
  });

  it('names a week by its ISO week number', () => {
    expect(weekNumber('2026-11-30')).toBe(49);
    expect(weekNumber('2025-12-29')).toBe(1);
  });
});

describe('heat map', () => {
  it.each([
    [0, 0], [1, 1], [2, 1], [3, 2], [4, 2], [5, 3], [7, 3], [8, 4], [40, 4],
  ])('puts %i bitten pigs on step %i of the five-step ramp', (count, level) => {
    expect(heatLevel(count)).toBe(level);
  });

  it('colours the steps from theme tokens only, so dark mode follows', () => {
    expect(HEAT_COLORS).toHaveLength(5);
    for (const colour of HEAT_COLORS) {
      expect(colour).not.toMatch(/#|rgb\(/);
      expect(colour).toMatch(/var\(--/);
    }
  });

  it('keeps the server rows in order with a cell per week', () => {
    const rows = heatRows(overview());
    expect(rows.map((r) => [r.locationId, r.name, r.depth, r.total])).toEqual([[2, 'Stald A', 1, 10], [3, 'Sektion 4', 2, 5]]);
    expect(rows[1].cells).toEqual([
      {week: 47, count: 0, color: HEAT_COLORS[0]},
      {week: 48, count: 2, color: HEAT_COLORS[1]},
      {week: 49, count: 3, color: HEAT_COLORS[2]},
    ]);
    expect(rows[0].cells[2].color).toBe(HEAT_COLORS[4]);
  });
});

describe('weekly bars', () => {
  it('scales each week to the busiest one, minor and severe stacked', () => {
    expect(weeklyBars(overview().weekly)).toEqual([
      {week: 47, minor: 0, severe: 0, minorPercent: 0, severePercent: 0},
      {week: 48, minor: 2, severe: 0, minorPercent: 25, severePercent: 0},
      {week: 49, minor: 6, severe: 2, minorPercent: 75, severePercent: 25},
    ]);
  });

  it('draws empty bars when nothing was bitten', () => {
    const bars = weeklyBars([{weekStart: '2026-11-30', minor: 0, severe: 0}]);
    expect(bars[0].minorPercent).toBe(0);
    expect(bars[0].severePercent).toBe(0);
  });

  it('sums the period, the empty state when it is 0', () => {
    expect(periodTotal(overview())).toBe(10);
    expect(periodTotal(overview({weekly: [{weekStart: '2026-11-30', minor: 0, severe: 0}]}))).toBe(0);
  });
});

describe('open outbreaks', () => {
  const nodes: TailBiteLocationNode[] = [
    {id: 1, parentId: null, name: 'Ejendom', depth: 0, sortOrder: 0, qrCode: 'a', removed: false},
    {id: 2, parentId: 1, name: 'Stald A', depth: 1, sortOrder: 0, qrCode: 'b', removed: false},
    {id: 3, parentId: 2, name: 'Sektion 4', depth: 2, sortOrder: 0, qrCode: 'c', removed: false},
  ];
  const openOutbreak = (id: number, locationId: number, assessed: boolean, oldestOpenFollowUp: string | null): TailBiteOverviewOutbreak => ({
    summary: {id, locationId, openedAt: '2026-11-30T06:12:00Z', assessed, openActions: assessed ? 1 : 0, closed: false, bittenPigs: 7, severePigs: 2},
    oldestOpenFollowUp,
  });

  it('titles each by its path, with its status, its bitten pigs and its oldest open follow-up', () => {
    const rows = overviewOutbreakRows([openOutbreak(5, 3, false, null), openOutbreak(6, 2, true, '2026-11-20')], nodes);
    expect(rows.map((r) => [r.id, r.title, r.status, r.bittenPigs, r.oldestOpenFollowUp])).toEqual([
      [5, 'Stald A › Sektion 4', 'needsAssessment', 7, null],
      [6, 'Stald A', 'followUp', 7, '2026-11-20'],
    ]);
    expect(rows[0].openedAt!.toISOString()).toBe('2026-11-30T06:12:00.000Z');
  });
});
