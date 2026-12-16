/** Mirrors C# `AdhocTaskStatusFilter`. */
export enum AdhocTaskStatusFilter {
  Open = 0,
  Completed = 1,
  Archived = 2,
}

/**
 * Wire-level filters for `POST adhoc/index`, mirroring C#
 * `AdhocTaskFiltersModel` (M5/P2) - every one of these is pushed into SQL
 * server-side, not applied in-memory. The UI-facing `AdhocFiltrationModel`
 * (ngrx, state/adhoc) uses a friendlier shape (string status/tagLogic); the
 * state facade maps between the two.
 */
export interface AdhocTaskFiltersModel {
  propertyId: number | null;
  areaId: number | null;
  /** Legacy status filter (old clients); the M6 list sends null and uses `tab`. */
  status: AdhocTaskStatusFilter | null;
  tagIds: number[];

  /** true = task must have ALL of tagIds; false = ANY. */
  tagsMatchAll: boolean;

  searchText: string | null;

  pageNumber: number;
  pageSize: number;
  sortColumn: string | null;
  sortAscending: boolean;

  // --- M6 (spec §17.1); applied by the server from their slice. ---
  /** 0 Open, 1 Done, 2 Archived, 3 ToDistribute; replaces status. */
  tab?: number | null;
  folderId?: number | null;
  includeSubfolders?: boolean;
  noFolder?: boolean;
  assigneeSiteId?: number | null;
  assigneeGroupId?: number | null;
  completedFrom?: string | null;
  completedTo?: string | null;
}
