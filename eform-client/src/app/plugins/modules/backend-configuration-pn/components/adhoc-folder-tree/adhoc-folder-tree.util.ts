import {AdhocFolderModel} from '../../models';

/**
 * Pure helpers behind `app-adhoc-folder-tree` (spec §12, W9–W11): building the nested tree from the flat
 * `GET adhoc/folders` rows, the drop-zone maths for native drag-and-drop, and the client-side pre-check of a folder
 * move. The server stays the authority; these only spare a request that would be refused.
 */

export interface AdhocFolderNode {
  folder: AdhocFolderModel;
  children: AdhocFolderNode[];
}

export type AdhocFolderDropZone = 'before' | 'inside' | 'after';

export type AdhocFolderDropTarget =
  | {kind: 'all'}
  | {kind: 'none'}
  | {kind: 'folder'; id: number; zone: AdhocFolderDropZone};

export type AdhocFolderDropResult =
  | {move: {id: number; parentId: number | null; beforeId: number | null}}
  | {errorKey: string; params?: Record<string, string>}
  | {noop: true};

export const ADHOC_FOLDER_PATH_SEPARATOR = ' › ';
export const ADHOC_MAX_FOLDER_DEPTH = 3;

export const ADHOC_FOLDER_ERROR_TOP_LEVEL = 'Drag to All tasks to make the folder top level.';
export const ADHOC_FOLDER_ERROR_INTO_ITSELF = 'The folder cannot be moved into itself.';
export const ADHOC_FOLDER_ERROR_INTO_SUBFOLDER = 'A folder cannot be moved into its own subfolder.';
export const ADHOC_FOLDER_ERROR_TOO_DEEP =
  'There can be at most three levels of folders. "{{name}}" has subfolders of its own and cannot be placed that deep.';

function byId(folders: AdhocFolderModel[]): Map<number, AdhocFolderModel> {
  return new Map(folders.map((f) => [f.id, f]));
}

/** Children of `parentId` in server order (the flat list is depth-first by sortOrder). */
function childrenOf(folders: AdhocFolderModel[], parentId: number | null): AdhocFolderModel[] {
  const ids = new Set(folders.map((f) => f.id));
  // A folder whose parent is missing is shown at the top level, as the server does.
  return folders.filter((f) =>
    parentId == null ? f.parentId == null || !ids.has(f.parentId) : f.parentId === parentId);
}

/** Nests the flat rows by parentId, keeping the server order. */
export function buildAdhocFolderTree(folders: AdhocFolderModel[]): AdhocFolderNode[] {
  const build = (parentId: number | null): AdhocFolderNode[] =>
    childrenOf(folders, parentId).map((folder) => ({folder, children: build(folder.id)}));
  return build(null);
}

/** Upper 30 % of a row = before it, lower 30 % = after it, the middle = inside it. */
export function adhocFolderDropZone(offsetY: number, height: number): AdhocFolderDropZone {
  if (!(height > 0)) {
    return 'inside';
  }
  const ratio = offsetY / height;
  if (ratio < 0.3) {
    return 'before';
  }
  if (ratio > 0.7) {
    return 'after';
  }
  return 'inside';
}

/** Levels in the folder's subtree, itself included: 1 for a leaf. */
export function adhocFolderHeight(folders: AdhocFolderModel[], id: number): number {
  const children = childrenOf(folders, id);
  return 1 + children.reduce((max, child) => Math.max(max, adhocFolderHeight(folders, child.id)), 0);
}

/** True when `id` lies somewhere below `ancestorId`. */
export function isAdhocFolderDescendant(folders: AdhocFolderModel[], ancestorId: number, id: number): boolean {
  const lookup = byId(folders);
  const seen = new Set<number>();
  let current = lookup.get(id)?.parentId ?? null;
  while (current != null && !seen.has(current)) {
    if (current === ancestorId) {
      return true;
    }
    seen.add(current);
    current = lookup.get(current)?.parentId ?? null;
  }
  return false;
}

function depthOf(folders: AdhocFolderModel[], id: number | null): number {
  if (id == null) {
    return 0;
  }
  return byId(folders).get(id)?.depth ?? 0;
}

/** The sibling after `id` under `parentId`, skipping `skipId`; null when it is the last. */
function nextSibling(folders: AdhocFolderModel[], parentId: number | null, id: number, skipId: number): number | null {
  const siblings = childrenOf(folders, parentId).filter((f) => f.id !== skipId);
  const index = siblings.findIndex((f) => f.id === id);
  return index >= 0 && index + 1 < siblings.length ? siblings[index + 1].id : null;
}

/**
 * Where a dropped folder lands, or why it cannot (W10, W11). Rules, in order: "Uden mappe" explains how to reach the
 * top level; "Alle opgaver" makes it top level; a folder row puts it inside, before or after that row. Then the move
 * into itself, into its own subfolder and past the third level are refused; an unchanged place is a no-op.
 */
export function resolveAdhocFolderDrop(
  folders: AdhocFolderModel[],
  movedId: number,
  target: AdhocFolderDropTarget,
): AdhocFolderDropResult {
  if (target.kind === 'none') {
    return {errorKey: ADHOC_FOLDER_ERROR_TOP_LEVEL};
  }
  const moved = byId(folders).get(movedId);
  if (!moved) {
    return {noop: true};
  }

  let parentId: number | null;
  let beforeId: number | null;
  if (target.kind === 'all') {
    parentId = null;
    beforeId = null;
  } else {
    const targetFolder = byId(folders).get(target.id);
    if (!targetFolder) {
      return {noop: true};
    }
    if (target.zone === 'inside') {
      parentId = targetFolder.id;
      beforeId = null;
    } else if (target.zone === 'before') {
      parentId = targetFolder.parentId;
      beforeId = targetFolder.id;
    } else {
      parentId = targetFolder.parentId;
      beforeId = nextSibling(folders, targetFolder.parentId, targetFolder.id, movedId);
    }
  }

  if (parentId === movedId) {
    return {errorKey: ADHOC_FOLDER_ERROR_INTO_ITSELF};
  }
  if (parentId != null && isAdhocFolderDescendant(folders, movedId, parentId)) {
    return {errorKey: ADHOC_FOLDER_ERROR_INTO_SUBFOLDER};
  }
  if (depthOf(folders, parentId) + adhocFolderHeight(folders, movedId) > ADHOC_MAX_FOLDER_DEPTH) {
    return {errorKey: ADHOC_FOLDER_ERROR_TOO_DEEP, params: {name: moved.name}};
  }

  const sameParent = (parentId ?? null) === (moved.parentId ?? null);
  if (sameParent && (beforeId === movedId || beforeId === nextSibling(folders, parentId, movedId, -1))) {
    return {noop: true};
  }
  return {move: {id: movedId, parentId, beforeId}};
}

/** The parent of a new folder: the selected one, or its parent when it is already on level 3 (W9). */
export function adhocNewFolderParentId(folders: AdhocFolderModel[], selectedId: number | null): number | null {
  if (selectedId == null) {
    return null;
  }
  const selected = byId(folders).get(selectedId);
  if (!selected) {
    return null;
  }
  return selected.depth >= ADHOC_MAX_FOLDER_DEPTH ? selected.parentId : selected.id;
}

/** "Drift › Stalde › Stald 3"; '' for null or an unknown id. */
export function adhocFolderPath(folders: AdhocFolderModel[], id: number | null): string {
  const lookup = byId(folders);
  const names: string[] = [];
  const seen = new Set<number>();
  let current = id == null ? undefined : lookup.get(id);
  while (current && !seen.has(current.id)) {
    names.unshift(current.name);
    seen.add(current.id);
    current = current.parentId == null ? undefined : lookup.get(current.parentId);
  }
  return names.join(ADHOC_FOLDER_PATH_SEPARATOR);
}

/** Every folder as a select option labelled with its full path, in tree order. */
export function adhocFolderOptions(folders: AdhocFolderModel[]): {id: number; label: string; depth: number}[] {
  return folders.map((f) => ({id: f.id, label: adhocFolderPath(folders, f.id), depth: f.depth}));
}

/** Collapsed folder ids from localStorage; [] when missing, unreadable or blocked. */
export function readCollapsedAdhocFolderIds(key: string): number[] {
  try {
    const raw = localStorage.getItem(key);
    if (!raw) {
      return [];
    }
    const parsed: unknown = JSON.parse(raw);
    return Array.isArray(parsed) ? parsed.filter((v): v is number => Number.isInteger(v)) : [];
  } catch {
    return [];
  }
}

/** Stores the collapsed folder ids; a blocked or full storage is ignored (the state then lives in memory only). */
export function writeCollapsedAdhocFolderIds(key: string, ids: number[]): void {
  try {
    localStorage.setItem(key, JSON.stringify(ids));
  } catch {
    // Private window or blocked site data: folding still works for this visit.
  }
}
