import {describe, expect, it} from 'vitest';
import {withCaseAssignee} from './case-assignee.helper';

describe('withCaseAssignee (MED-delete B)', () => {
  const sites = [{id: 1, name: 'Aktiv'}, {id: 2, name: 'Ophørt for længe siden'}];
  const options = [{id: 1, name: 'Aktiv', description: ''}];

  it('appends the case assignee the picker no longer offers, named from the sites', () => {
    expect(withCaseAssignee(options, sites, 2, [1])).toEqual([...options, {id: 2, name: 'Ophørt for længe siden', description: ''}]);
  });

  it('leaves the options as they are when the assignee is offered, unknown or missing', () => {
    expect(withCaseAssignee(options, sites, 1, [1])).toBe(options);
    expect(withCaseAssignee(options, sites, 99, [1])).toBe(options);
    expect(withCaseAssignee(options, sites, null, [1])).toBe(options);
  });

  it('keeps out an assignee the server listed but the picker filters out (other property, no task management)', () => {
    expect(withCaseAssignee(options, sites, 2, [1, 2])).toBe(options);
  });
});
