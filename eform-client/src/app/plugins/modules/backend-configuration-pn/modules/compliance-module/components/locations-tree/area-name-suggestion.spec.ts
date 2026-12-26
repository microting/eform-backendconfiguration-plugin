import {describe, expect, it} from 'vitest';
import {LocationModule, PropertyLocationKind, PropertyLocationModel} from '../../models/compliance-locations.models';
import {suggestAreaName} from './area-name-suggestion';

function area(id: number, name: string, areaTypeId: number | null = null, children: PropertyLocationModel[] = [],
              parentId: number | null = null): PropertyLocationModel {
  return {
    id, parentId, kind: PropertyLocationKind.Stable, name, sortOrder: id, areaTypeId,
    modules: [LocationModule.Compliance], liveControlCount: 0, children,
  };
}

const FARESTALD = {id: 7, name: 'Farestald'};

/** The tree's areas flat, as the tree component's rows hold them. */
function flat(tree: PropertyLocationModel[]): PropertyLocationModel[] {
  return tree.flatMap(area => [area, ...flat(area.children)]);
}

const suggest = (tree: PropertyLocationModel[], parentId: number | null) =>
  suggestAreaName(FARESTALD, flat(tree), parentId);

describe('suggestAreaName', () => {
  it('suggests "Farestald" when the property has no area of the type', () => {
    expect(suggest([area(1, 'Stald 1')], null)).toBe('Farestald');
    expect(suggest([], null)).toBe('Farestald');
  });

  it('suggests "Farestald 2" with "Farestald" and "Farestald 3" among the siblings', () => {
    const tree = [area(1, 'Farestald', 7), area(2, 'Farestald 3', 7)];
    expect(suggest(tree, null)).toBe('Farestald 2');
  });

  it('suggests "Farestald 2" when an area of the type exists elsewhere on the property', () => {
    const tree = [
      area(1, 'Stald 1', null, [area(2, 'Farestald', 7, [], 1)]),
      area(3, 'Stald 2'),
    ];
    expect(suggest(tree, 3)).toBe('Farestald 2');
    expect(suggest(tree, null)).toBe('Farestald 2');
  });

  it('counts "farestald 2 " as taken', () => {
    const tree = [area(1, 'Farestald', 7), area(2, 'farestald 2 ')];
    expect(suggest(tree, null)).toBe('Farestald 3');
  });

  it('numbers when an untyped sibling already holds the bare name', () => {
    const tree = [area(1, 'Stald 1', null, [area(2, ' FARESTALD', null, [], 1)])];
    expect(suggest(tree, 1)).toBe('Farestald 2');
    // Not a sibling at the top: the bare name is free there.
    expect(suggest(tree, null)).toBe('Farestald');
  });
});
