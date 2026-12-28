import {describe, expect, it} from 'vitest';
import {nextTankName, parsePropertyIds} from './compliance-miljoetilsyn.models';

describe('compliance-miljoetilsyn models', () => {
  it('parsePropertyIds keeps the positive whole numbers once, in order', () => {
    expect(parsePropertyIds('3, 1,x,3,-2,0,1.5,7')).toEqual([3, 1, 7]);
    expect(parsePropertyIds(null)).toEqual([]);
    expect(parsePropertyIds('')).toEqual([]);
  });

  it('nextTankName takes the lowest free number, case ignored', () => {
    expect(nextTankName([], 'Gyllebeholder')).toBe('Gyllebeholder 1');
    expect(nextTankName(['gyllebeholder 1', 'Gyllebeholder 3 '], 'Gyllebeholder')).toBe('Gyllebeholder 2');
  });
});
