/**
 * The browser draft of "Ejendomme › Opsætning" (N3, E3, E7): the cells changed since the matrix was read, kept until
 * "Godkend og overfør". Pure functions over an immutable record, so the page only stores and renders the result.
 */
import {
  AREA_MATRIX_MAX_CELL_COUNT,
  AreaMatrixChangeModel,
  AreaMatrixRowModel,
  AreaMatrixTypeModel,
  matrixCount,
} from './compliance-area-matrix.models';

/** One changed cell. The PUT's names, plus the names the "Godkend og overfør" list shows. */
export interface AreaMatrixDraftCell {
  propertyId: number;
  typeId: number;
  propertyName: string;
  typeName: string;
  /** The cell's count when the draft first changed it. */
  expectedCount: number;
  targetCount: number;
  /** The areas chosen to close (a cell of 2 or more); empty otherwise. */
  closeLocationIds: number[];
}

/** `${propertyId}|${typeId}` → the changed cell. */
export type AreaMatrixDraft = Readonly<Record<string, AreaMatrixDraftCell>>;

/** What a bulk action changed, and how many cells of 2 or more it left alone (E3). */
export interface AreaMatrixBulkResult {
  draft: AreaMatrixDraft;
  skipped: number;
}

export const AREA_MATRIX_DRAFT_STORAGE_PREFIX = 'bcpn.compliance.area-matrix.draft.';

export function areaMatrixDraftStorageKey(scope: string): string {
  return `${AREA_MATRIX_DRAFT_STORAGE_PREFIX}${scope}`;
}

export function draftCellKey(propertyId: number, typeId: number): string {
  return `${propertyId}|${typeId}`;
}

/** The count the cell shows: the draft's when it changed the cell, else the matrix's. */
export function draftTarget(draft: AreaMatrixDraft, row: AreaMatrixRowModel, typeId: number): number {
  return draft[draftCellKey(row.propertyId, typeId)]?.targetCount ?? matrixCount(row, typeId);
}

/**
 * Sets one cell. The count it is compared with stays the one seen when the cell was first changed; a cell set back to
 * that count, closing nothing, leaves the draft.
 */
export function setDraftCell(draft: AreaMatrixDraft, row: AreaMatrixRowModel, type: AreaMatrixTypeModel,
                             targetCount: number, closeLocationIds: number[] = []): AreaMatrixDraft {
  const key = draftCellKey(row.propertyId, type.id);
  const expectedCount = draft[key]?.expectedCount ?? matrixCount(row, type.id);
  const target = Math.max(0, Math.min(AREA_MATRIX_MAX_CELL_COUNT, targetCount));
  const next = {...draft};
  if (target === expectedCount && closeLocationIds.length === 0) {
    delete next[key];
  } else {
    next[key] = {
      propertyId: row.propertyId, typeId: type.id, propertyName: row.name, typeName: type.name, expectedCount,
      targetCount: target, closeLocationIds: [...closeLocationIds],
    };
  }
  return next;
}

/** Whether lowering the cell needs the user to choose which areas close: it holds 2 or more now (E3). */
export function needsAreaChoice(row: AreaMatrixRowModel, typeId: number): boolean {
  return matrixCount(row, typeId) >= 2;
}

/**
 * The checkbox (Skallen variant A): a ticked cell goes to 0, an empty one goes back to what it holds, or to 1 when it
 * holds nothing. Null when unticking needs the cell dialog (2 or more now, E3).
 */
export function toggleDraftCell(draft: AreaMatrixDraft, row: AreaMatrixRowModel,
                                type: AreaMatrixTypeModel): AreaMatrixDraft | null {
  if (draftTarget(draft, row, type.id) > 0) {
    return needsAreaChoice(row, type.id) ? null : setDraftCell(draft, row, type, 0);
  }
  return setDraftCell(draft, row, type, Math.max(1, matrixCount(row, type.id)));
}

/**
 * The column header: when every shown row has the type, each goes to 0; otherwise each empty one goes back to what it
 * holds, or to 1. A cell of 2 or more is never lowered (E3).
 */
export function setDraftColumn(draft: AreaMatrixDraft, rows: readonly AreaMatrixRowModel[],
                               type: AreaMatrixTypeModel): AreaMatrixBulkResult {
  const clearing = rows.length > 0 && rows.every(row => draftTarget(draft, row, type.id) > 0);
  let next = draft;
  let skipped = 0;
  for (const row of rows) {
    if (clearing) {
      if (needsAreaChoice(row, type.id)) {
        skipped++;
      } else {
        next = setDraftCell(next, row, type, 0);
      }
    } else if (draftTarget(next, row, type.id) === 0) {
      next = setDraftCell(next, row, type, Math.max(1, matrixCount(row, type.id)));
    }
  }
  return {draft: next, skipped};
}

/**
 * "Kopiér række": the source row's counts in the given (shown) columns onto every other given row. A cell of 2 or more
 * is never lowered (E3); a cell already at the source's count is left as it is.
 */
export function copyDraftRow(draft: AreaMatrixDraft, rows: readonly AreaMatrixRowModel[], source: AreaMatrixRowModel,
                             types: readonly AreaMatrixTypeModel[]): AreaMatrixBulkResult {
  const wantedByType = new Map(types.map(type => [type.id, draftTarget(draft, source, type.id)]));
  let next = draft;
  let skipped = 0;
  for (const row of rows) {
    if (row.propertyId === source.propertyId) {
      continue;
    }
    for (const type of types) {
      const wanted = wantedByType.get(type.id)!;
      if (wanted === draftTarget(next, row, type.id)) {
        continue;
      }
      if (wanted < matrixCount(row, type.id) && needsAreaChoice(row, type.id)) {
        skipped++;
      } else {
        next = setDraftCell(next, row, type, wanted);
      }
    }
  }
  return {draft: next, skipped};
}

/** "+n · −m i kladden på k ejendomme". */
export function draftTotals(draft: AreaMatrixDraft): {plus: number; minus: number; properties: number} {
  let plus = 0;
  let minus = 0;
  const properties = new Set<number>();
  for (const cell of Object.values(draft)) {
    const delta = cell.targetCount - cell.expectedCount;
    plus += Math.max(0, delta);
    minus += Math.max(0, -delta);
    properties.add(cell.propertyId);
  }
  return {plus, minus, properties: properties.size};
}

/** The PUT's body: the changed cells, by property, then type. */
export function draftChanges(draft: AreaMatrixDraft): AreaMatrixChangeModel[] {
  return Object.values(draft)
    .sort((a, b) => a.propertyId - b.propertyId || a.typeId - b.typeId)
    .map(cell => ({
      propertyId: cell.propertyId, typeId: cell.typeId, targetCount: cell.targetCount,
      expectedCount: cell.expectedCount, closeLocationIds: cell.closeLocationIds.length ? cell.closeLocationIds : null,
    }));
}

/** The draft's cells per property, by property name (Danish order), then type name: the "Godkend og overfør" list. */
export function draftByProperty(draft: AreaMatrixDraft): {propertyName: string; cells: AreaMatrixDraftCell[]}[] {
  const groups = new Map<number, AreaMatrixDraftCell[]>();
  for (const cell of Object.values(draft)) {
    const group = groups.get(cell.propertyId);
    if (group) {
      group.push(cell);
    } else {
      groups.set(cell.propertyId, [cell]);
    }
  }
  const da = (a: string, b: string) => a.localeCompare(b, 'da');
  return [...groups.values()]
    .map(cells => ({propertyName: cells[0].propertyName, cells: cells.sort((a, b) => da(a.typeName, b.typeName))}))
    .sort((a, b) => da(a.propertyName, b.propertyName));
}

const isCount = (x: unknown): x is number => typeof x === 'number' && Number.isInteger(x) && x >= 0;

/** A stored draft, or {} when it is missing or does not parse. */
export function parseDraft(stored: unknown): AreaMatrixDraft {
  if (!stored || typeof stored !== 'object' || Array.isArray(stored)) {
    return {};
  }
  const draft: Record<string, AreaMatrixDraftCell> = {};
  for (const value of Object.values(stored as Record<string, unknown>)) {
    const cell = value as Partial<AreaMatrixDraftCell> | null;
    if (!cell || !isCount(cell.propertyId) || !isCount(cell.typeId) || !isCount(cell.expectedCount)
      || !isCount(cell.targetCount) || cell.targetCount > AREA_MATRIX_MAX_CELL_COUNT
      || typeof cell.propertyName !== 'string' || typeof cell.typeName !== 'string'
      || !Array.isArray(cell.closeLocationIds) || !cell.closeLocationIds.every(isCount)) {
      return {};
    }
    draft[draftCellKey(cell.propertyId, cell.typeId)] = cell as AreaMatrixDraftCell;
  }
  return draft;
}
