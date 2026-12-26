import {describe, expect, it} from 'vitest';
import {
  AreaMatrixRowModel,
  AreaMatrixTypeModel,
  groupMatrixColumns,
  matrixAddressLine,
  matrixCount,
} from './compliance-area-matrix.models';
import {PropertyLocationKind} from './compliance-locations.models';

const type = (id: number, kind: PropertyLocationKind): AreaMatrixTypeModel =>
  ({id, name: `T${id}`, kind, color: null, sortOrder: id});
const row = (cells: Record<string, number>, address: string | null = null): AreaMatrixRowModel =>
  ({propertyId: 1, name: 'Hedegård', address, cells, untypedCount: 0});

describe('groupMatrixColumns', () => {
  it('groups in Skallen order (Stalde, Rum, Udendørs), keeps the server order inside a group and drops empty groups', () => {
    const groups = groupMatrixColumns([
      type(5, PropertyLocationKind.Outdoor), type(2, PropertyLocationKind.Stable), type(1, PropertyLocationKind.Stable),
    ]);
    expect(groups.map(g => [g.kind, g.label, g.types.map(t => t.id)])).toEqual([
      [PropertyLocationKind.Stable, 'Compliance area matrix: Stables', [2, 1]],
      [PropertyLocationKind.Outdoor, 'Compliance area matrix: Outdoor', [5]],
    ]);
  });

  it('has no groups without types', () => {
    expect(groupMatrixColumns([])).toEqual([]);
  });
});

describe('matrixCount and matrixAddressLine', () => {
  it('reads a missing type as 0', () => {
    expect(matrixCount(row({'3': 2}), 3)).toBe(2);
    expect(matrixCount(row({'3': 2}), 4)).toBe(0);
  });

  it('shows the address only when it says more than the name', () => {
    expect(matrixAddressLine(row({}, ' Vejen 1 '))).toBe('Vejen 1');
    expect(matrixAddressLine(row({}, 'Hedegård'))).toBeNull();
    expect(matrixAddressLine(row({}, '  '))).toBeNull();
    expect(matrixAddressLine(row({}, null))).toBeNull();
  });
});
