/** One row of `GET adhoc/folders`: the tree is flat, ordered depth-first by sortOrder (C# `AdhocFolderModel`). */
export interface AdhocFolderModel {
  id: number;
  name: string;
  parentId: number | null;
  sortOrder: number;
  /** 1 = top level, at most 3. */
  depth: number;
  /** Open (ny + igang) tasks directly in the folder, within the caller's property scope. */
  openCount: number;
  /** openCount plus every subfolder's. */
  openCountInclSub: number;
}

/** `GET adhoc/folders/summary`: open counts of the tree's two fixed rows, in the same scope as the tree. */
export interface AdhocFolderSummaryModel {
  /** "Alle opgaver": every folder and none. */
  allOpenCount: number;
  /** "Uden mappe". */
  noFolderOpenCount: number;
}

export interface AdhocFolderCreateModel {
  name: string;
  /** null = top level; a level-3 parent creates a sibling of it. */
  parentId: number | null;
}

export interface AdhocFolderMoveModel {
  /** null = top level ("Alle opgaver"). */
  parentId: number | null;
  /** The sibling to land before; null = last. */
  beforeId: number | null;
}

export interface AdhocFolderDeleteResult {
  dryRun: boolean;
  folderCount: number;
  movedTaskCount: number;
}

export interface AdhocTasksMoveModel {
  taskIds: number[];
  /** null = "Uden mappe". */
  folderId: number | null;
}

export interface AdhocTasksMoveResult {
  moved: number;
}
