import {describe, expect, it} from 'vitest';
import {
  WorkerResignReason,
  dayText,
  groupsSummary,
  hireMonthText,
  propertyNamesText,
  propertyTowns,
  propertyTownsText,
  referencePeriodText,
  resignReasonLabel,
} from './compliance-workers.models';

describe('compliance-workers models', () => {
  it('groups the properties by town, most first, then by name; a property without a town counts under its name', () => {
    const properties = [
      {id: 1, name: 'Hedegård', city: 'Vejen'},
      {id: 2, name: 'Bakkegård', city: 'Grindsted'},
      {id: 3, name: 'Engly', city: 'Grindsted'},
      {id: 4, name: 'Skovly', city: 'Grindsted'},
      {id: 5, name: 'Mosegård', city: null},
      {id: 6, name: 'Åbo', city: '  '},
    ];
    expect(propertyTowns(properties)).toEqual([
      {town: 'Grindsted', count: 3},
      {town: 'Mosegård', count: 1},
      {town: 'Vejen', count: 1},
      {town: 'Åbo', count: 1},
    ]);
    expect(propertyTownsText(properties)).toBe('Grindsted 3 · Mosegård 1 · Vejen 1 · Åbo 1');
    expect(propertyTownsText([])).toBe('');
    expect(propertyNamesText(properties)).toBe('Bakkegård, Engly, Hedegård, Mosegård, Skovly, Åbo');
  });

  it('writes Ansat as MM-YYYY, a day as dd-MM-yyyy and 48 t as "4 m" / "12 m", with "—" for none', () => {
    expect(hireMonthText('2026-03-15')).toBe('03-2026');
    expect(hireMonthText(null)).toBe('—');
    expect(hireMonthText(undefined)).toBe('—');
    expect(dayText('2026-11-30')).toBe('30-11-2026');
    expect(dayText(null)).toBe('—');
    expect(referencePeriodText(4)).toBe('4 m');
    expect(referencePeriodText(12)).toBe('12 m');
    expect(referencePeriodText(null)).toBe('—');
    expect(referencePeriodText(6)).toBe('—');
  });

  it('shows the first two groups, then the rest as a count', () => {
    expect(groupsSummary([])).toEqual({names: [], more: 0});
    expect(groupsSummary([{id: 1, name: 'A'}, {id: 2, name: 'B'}])).toEqual({names: ['A', 'B'], more: 0});
    expect(groupsSummary([{id: 1, name: 'A'}, {id: 2, name: 'B'}, {id: 3, name: 'C'}, {id: 4, name: 'D'}]))
      .toEqual({names: ['A', 'B'], more: 2});
  });

  it('names the five resign reasons by their stored numbers', () => {
    expect(resignReasonLabel(WorkerResignReason.OwnRequest)).toBe('Compliance workers: Resigned at own request');
    expect(resignReasonLabel(WorkerResignReason.SeasonEnded)).toBe('Compliance workers: Seasonal employment ended');
    expect(resignReasonLabel(5)).toBe('Compliance workers: Other');
    expect(resignReasonLabel(null)).toBeNull();
    expect(resignReasonLabel(9 as WorkerResignReason)).toBeNull();
  });
});
