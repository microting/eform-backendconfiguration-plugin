import {describe, expect, it} from 'vitest';
import {nextTankName, parsePropertyIds, sectionNames} from './compliance-miljoetilsyn.models';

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

  it('sectionNames follows Skallen: empty Fra and Til is the bare name, else numbered, at most 100', () => {
    expect(sectionNames(' Gylleudslusning ', null, null)).toEqual(['Gylleudslusning']);
    expect(sectionNames('Klima', 1, 3)).toEqual(['Klima 1', 'Klima 2', 'Klima 3']);
    expect(sectionNames('Klima', 4, 2)).toEqual(['Klima 4']);
    expect(sectionNames('Klima', null, 2)).toEqual(['Klima 1', 'Klima 2']);
    expect(sectionNames('Klima', 5, null)).toEqual(['Klima 5']);
    expect(sectionNames('Klima', 1, 500)).toHaveLength(100);
    expect(sectionNames('  ', 1, 3)).toEqual([]);
  });
});
