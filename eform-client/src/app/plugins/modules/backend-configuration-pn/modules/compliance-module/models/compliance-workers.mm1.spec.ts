import {describe, expect, it} from 'vitest';
import {workerInitials, workerPropertiesCell} from './compliance-workers.models';

/** Medarbejdere ▸ Oversigt (MM-1): the Ejendomme cell and the initials of the avatar and sub-line. */
describe('compliance-workers models (MM-1)', () => {
  it('shows one property by its name, without a count', () => {
    expect(workerPropertiesCell([{id: 1, name: 'TEST PERFORMANCE', city: null}]))
      .toEqual({kind: 'one', name: 'TEST PERFORMANCE'});
    expect(workerPropertiesCell([{id: 1, name: 'Hedegård', city: 'Vejen'}])).toEqual({kind: 'one', name: 'Hedegård'});
  });

  it('shows nothing for no property', () => {
    expect(workerPropertiesCell([])).toEqual({kind: 'none'});
  });

  it('groups several properties by town, "Uden by" last', () => {
    expect(workerPropertiesCell([
      {id: 1, name: 'A', city: 'Vejen'},
      {id: 2, name: 'B', city: null},
      {id: 3, name: 'C', city: 'Vejen'},
    ])).toEqual({kind: 'towns', towns: [{town: 'Vejen', count: 2}, {town: null, count: 1}]});
  });

  it('counts several properties when none has a town', () => {
    expect(workerPropertiesCell([
      {id: 1, name: 'A', city: null},
      {id: 2, name: 'B', city: ' '},
      {id: 3, name: 'C'},
    ])).toEqual({kind: 'count', count: 3});
  });

  it('uses the worker\'s own initials, else the first letters of the first and last name', () => {
    expect(workerInitials({initials: 'MLU', firstName: 'Mette', lastName: 'Lund'})).toBe('MLU');
    expect(workerInitials({initials: null, firstName: '3', lastName: 'Skift'})).toBe('3S');
    expect(workerInitials({initials: '', firstName: 'bruger', lastName: 'test'})).toBe('BT');
    expect(workerInitials({initials: null, firstName: 'Ivan', lastName: ''})).toBe('I');
  });
});
