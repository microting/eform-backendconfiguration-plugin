import {describe, expect, it} from 'vitest';
import {AreaMatrixRowModel, AreaMatrixTypeModel} from './compliance-area-matrix.models';
import {
  AreaMatrixDraft,
  copyDraftRow,
  draftByProperty,
  draftChanges,
  draftTarget,
  draftTotals,
  parseDraft,
  setDraftCell,
  setDraftColumn,
  toggleDraftCell,
} from './compliance-area-matrix-draft';
import {PropertyLocationKind} from './compliance-locations.models';

const STALD: AreaMatrixTypeModel = {id: 1, name: 'Slagtesvin', kind: PropertyLocationKind.Stable, color: null, sortOrder: 1};
const RUM: AreaMatrixTypeModel = {id: 2, name: 'Vaskerum', kind: PropertyLocationKind.Room, color: null, sortOrder: 1};
const row = (propertyId: number, name: string, cells: Record<string, number>): AreaMatrixRowModel =>
  ({propertyId, name, address: null, cells, untypedCount: 0});
const HEDE = row(10, 'Hedegård', {'1': 2, '2': 1});
const BAKKE = row(11, 'Bakkegården', {});
const MOSE = row(12, 'Mosegården', {'2': 1});

describe('the Opsætning draft', () => {
  it('keeps the count first seen, and drops a cell set back to it', () => {
    let draft: AreaMatrixDraft = setDraftCell({}, BAKKE, STALD, 2);
    expect(draft['11|1']).toEqual({propertyId: 11, typeId: 1, propertyName: 'Bakkegården', typeName: 'Slagtesvin',
      expectedCount: 0, targetCount: 2, closeLocationIds: []});
    draft = setDraftCell(draft, BAKKE, STALD, 3);
    expect(draft['11|1'].expectedCount).toBe(0);
    expect(draftTarget(draft, BAKKE, 1)).toBe(3);
    expect(setDraftCell(draft, BAKKE, STALD, 0)).toEqual({});
    expect(setDraftCell({}, BAKKE, STALD, 99)['11|1'].targetCount).toBe(20);
  });

  it('ticks an empty cell to 1, unticks a 1 to 0, and asks for a cell that holds 2 or more (E3)', () => {
    expect(draftTarget(toggleDraftCell({}, BAKKE, STALD)!, BAKKE, 1)).toBe(1);
    expect(draftTarget(toggleDraftCell({}, MOSE, RUM)!, MOSE, 2)).toBe(0);
    expect(toggleDraftCell({}, HEDE, STALD)).toBeNull();
    // A cell of 2 the user chose to close entirely goes back to what it holds.
    const closed = setDraftCell({}, HEDE, STALD, 0, [5, 6]);
    expect(toggleDraftCell(closed, HEDE, STALD)).toEqual({});
  });

  it('sets a column on every shown row, and clears it only where no choice is needed', () => {
    const set = setDraftColumn({}, [HEDE, BAKKE, MOSE], STALD);
    expect(set.skipped).toBe(0);
    expect([HEDE, BAKKE, MOSE].map(r => draftTarget(set.draft, r, 1))).toEqual([2, 1, 1]);

    const cleared = setDraftColumn(set.draft, [HEDE, BAKKE, MOSE], STALD);
    expect(cleared.skipped).toBe(1);
    expect([HEDE, BAKKE, MOSE].map(r => draftTarget(cleared.draft, r, 1))).toEqual([2, 0, 0]);
    expect(cleared.draft).toEqual({});
  });

  it('copies a row onto the other shown rows, never lowering a cell of 2 or more', () => {
    const copied = copyDraftRow({}, [HEDE, BAKKE, MOSE], BAKKE, [STALD, RUM]);
    expect(copied.skipped).toBe(1);
    expect(draftTarget(copied.draft, HEDE, 1)).toBe(2);
    expect(draftTarget(copied.draft, HEDE, 2)).toBe(0);
    expect(draftTarget(copied.draft, MOSE, 2)).toBe(0);

    const up = copyDraftRow({}, [HEDE, BAKKE], HEDE, [STALD]);
    expect(draftTarget(up.draft, BAKKE, 1)).toBe(2);
    expect(draftTarget(up.draft, BAKKE, 2), 'a hidden column is not copied').toBe(0);
  });

  it('counts the draft and sends it by property, then type', () => {
    let draft = setDraftCell({}, MOSE, RUM, 0);
    draft = setDraftCell(draft, BAKKE, STALD, 2);
    draft = setDraftCell(draft, HEDE, STALD, 1, [7]);
    expect(draftTotals(draft)).toEqual({plus: 2, minus: 2, properties: 3});
    expect(draftChanges(draft)).toEqual([
      {propertyId: 10, typeId: 1, targetCount: 1, expectedCount: 2, closeLocationIds: [7]},
      {propertyId: 11, typeId: 1, targetCount: 2, expectedCount: 0, closeLocationIds: null},
      {propertyId: 12, typeId: 2, targetCount: 0, expectedCount: 1, closeLocationIds: null},
    ]);
    expect(draftByProperty(draft).map(g => g.propertyName)).toEqual(['Bakkegården', 'Hedegård', 'Mosegården']);
  });

  it('reads back a stored draft, and ignores one that does not parse', () => {
    const draft = setDraftCell({}, BAKKE, STALD, 2);
    expect(parseDraft(JSON.parse(JSON.stringify(draft)))).toEqual(draft);
    expect(parseDraft(null)).toEqual({});
    expect(parseDraft([1])).toEqual({});
    expect(parseDraft({'11|1': {...draft['11|1'], targetCount: -1}})).toEqual({});
    expect(parseDraft({'11|1': {...draft['11|1'], closeLocationIds: 'x'}})).toEqual({});
  });
});
