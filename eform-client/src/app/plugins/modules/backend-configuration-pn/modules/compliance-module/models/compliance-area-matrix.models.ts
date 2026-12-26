/**
 * TypeScript mirrors of the Opsætning matrix API (Infrastructure/Models/ComplianceLocations/AreaMatrixModels.cs),
 * camelCase as the host serialises them.
 */
import {PropertyLocationKind} from './compliance-locations.models';

/** A column: one of the customer's open area types. */
export interface AreaMatrixTypeModel {
  id: number;
  name: string;
  kind: PropertyLocationKind;
  /** An eBoard colour (lowercase), or null. */
  color: string | null;
  sortOrder: number;
}

/** A live property's row. */
export interface AreaMatrixRowModel {
  propertyId: number;
  name: string;
  address: string | null;
  /** Type id → the open top-level areas of that type; a missing type is 0. JSON keys are strings. */
  cells: Record<string, number>;
  /** "+n uden type": the open areas without a type, and those below another area. */
  untypedCount: number;
}

export interface AreaMatrixModel {
  /** The columns, in the order of the "Typer" list (kind, then sort order). */
  types: AreaMatrixTypeModel[];
  /** One page of properties, by name. */
  rows: AreaMatrixRowModel[];
  /** The properties that match the search, on every page. */
  total: number;
}

/** The query of one page. */
export interface AreaMatrixQuery {
  search: string;
  page: number;
  pageSize: number;
}

/** The most properties on one page (AreaMatrixService.MaxPageSize). */
export const AREA_MATRIX_PAGE_SIZE = 200;

/** A header group: Stalde, Rum or Udendørs, with its types in column order. */
export interface AreaMatrixGroup {
  kind: PropertyLocationKind;
  /** The i18n key of the group's name. */
  label: string;
  types: AreaMatrixTypeModel[];
}

const GROUP_LABELS: Readonly<Record<PropertyLocationKind, string>> = {
  [PropertyLocationKind.Stable]: 'Compliance area matrix: Stables',
  [PropertyLocationKind.Room]: 'Compliance area matrix: Rooms',
  [PropertyLocationKind.Outdoor]: 'Compliance area matrix: Outdoor',
};

const KIND_ORDER = [PropertyLocationKind.Stable, PropertyLocationKind.Room, PropertyLocationKind.Outdoor];

/**
 * The header groups in Skallen's order (Stalde, Rum, Udendørs); a kind without a type has no group. The types keep
 * the server's order within their group.
 */
export function groupMatrixColumns(types: readonly AreaMatrixTypeModel[]): AreaMatrixGroup[] {
  return KIND_ORDER
    .map(kind => ({kind, label: GROUP_LABELS[kind], types: types.filter(t => t.kind === kind)}))
    .filter(group => group.types.length > 0);
}

/** The count in a cell; 0 when the property has no open top-level area of the type. */
export function matrixCount(row: AreaMatrixRowModel, typeId: number): number {
  return row.cells[typeId] ?? 0;
}

/** The address line under a property's name: only when it says more than the name. */
export function matrixAddressLine(row: AreaMatrixRowModel): string | null {
  const address = row.address?.trim();
  return address && address !== row.name.trim() ? address : null;
}
