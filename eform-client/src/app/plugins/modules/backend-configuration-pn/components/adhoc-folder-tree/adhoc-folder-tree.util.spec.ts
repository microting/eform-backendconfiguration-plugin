import {describe, expect, it, vi} from 'vitest';
import {AdhocFolderModel} from '../../models';
import {
  ADHOC_FOLDER_ERROR_INTO_ITSELF,
  ADHOC_FOLDER_ERROR_INTO_SUBFOLDER,
  ADHOC_FOLDER_ERROR_TOO_DEEP,
  ADHOC_FOLDER_ERROR_TOP_LEVEL,
  adhocFolderDropZone,
  adhocFolderHeight,
  adhocFolderOptions,
  adhocFolderPath,
  adhocNewFolderParentId,
  buildAdhocFolderTree,
  isAdhocFolderDescendant,
  readCollapsedAdhocFolderIds,
  resolveAdhocFolderDrop,
  writeCollapsedAdhocFolderIds,
} from './adhoc-folder-tree.util';

function folder(id: number, name: string, parentId: number | null, depth: number): AdhocFolderModel {
  return {id, name, parentId, depth, sortOrder: id * 1024, openCount: 0, openCountInclSub: 0};
}

/**
 * Drift (1)
 *   Stalde (2)
 *     Stald 1 (3)
 *   Værksted (4)
 * Kontor (5)
 *   Arkiv (6)
 * Have (7)
 */
const FOLDERS: AdhocFolderModel[] = [
  folder(1, 'Drift', null, 1),
  folder(2, 'Stalde', 1, 2),
  folder(3, 'Stald 1', 2, 3),
  folder(4, 'Værksted', 1, 2),
  folder(5, 'Kontor', null, 1),
  folder(6, 'Arkiv', 5, 2),
  folder(7, 'Have', null, 1),
];

describe('adhoc-folder-tree.util', () => {
  it('buildTree_nestsByParentId_keepsOrder', () => {
    const tree = buildAdhocFolderTree(FOLDERS);

    expect(tree.map((n) => n.folder.name)).toEqual(['Drift', 'Kontor', 'Have']);
    expect(tree[0].children.map((n) => n.folder.name)).toEqual(['Stalde', 'Værksted']);
    expect(tree[0].children[0].children.map((n) => n.folder.name)).toEqual(['Stald 1']);
    expect(tree[1].children.map((n) => n.folder.name)).toEqual(['Arkiv']);
  });

  it('dropZone_boundaries', () => {
    expect(adhocFolderDropZone(29, 100)).toBe('before');
    expect(adhocFolderDropZone(30, 100)).toBe('inside');
    expect(adhocFolderDropZone(70, 100)).toBe('inside');
    expect(adhocFolderDropZone(71, 100)).toBe('after');
    expect(adhocFolderDropZone(5, 0)).toBe('inside');
  });

  it('height and descendant helpers', () => {
    expect(adhocFolderHeight(FOLDERS, 3)).toBe(1);
    expect(adhocFolderHeight(FOLDERS, 1)).toBe(3);
    expect(adhocFolderHeight(FOLDERS, 5)).toBe(2);
    expect(isAdhocFolderDescendant(FOLDERS, 1, 3)).toBe(true);
    expect(isAdhocFolderDescendant(FOLDERS, 3, 1)).toBe(false);
    expect(isAdhocFolderDescendant(FOLDERS, 5, 3)).toBe(false);
  });

  it('resolveFolderDrop_intoItself', () => {
    expect(resolveAdhocFolderDrop(FOLDERS, 5, {kind: 'folder', id: 5, zone: 'inside'}))
      .toEqual({errorKey: ADHOC_FOLDER_ERROR_INTO_ITSELF});
  });

  it('resolveFolderDrop_intoOwnSubfolder', () => {
    expect(resolveAdhocFolderDrop(FOLDERS, 1, {kind: 'folder', id: 3, zone: 'inside'}))
      .toEqual({errorKey: ADHOC_FOLDER_ERROR_INTO_SUBFOLDER});
    expect(resolveAdhocFolderDrop(FOLDERS, 1, {kind: 'folder', id: 3, zone: 'before'}))
      .toEqual({errorKey: ADHOC_FOLDER_ERROR_INTO_SUBFOLDER});
  });

  it('resolveFolderDrop_tooDeep_namesTheMovedFolder', () => {
    // Drift has two levels below it; inside the level-2 "Arkiv" it would reach level 5.
    expect(resolveAdhocFolderDrop(FOLDERS, 1, {kind: 'folder', id: 6, zone: 'inside'}))
      .toEqual({errorKey: ADHOC_FOLDER_ERROR_TOO_DEEP, params: {name: 'Drift'}});
    // Kontor (height 2) inside the level-2 "Værksted" = level 4.
    expect(resolveAdhocFolderDrop(FOLDERS, 5, {kind: 'folder', id: 4, zone: 'inside'}))
      .toEqual({errorKey: ADHOC_FOLDER_ERROR_TOO_DEEP, params: {name: 'Kontor'}});
    // Kontor inside a top-level folder = level 3: allowed.
    expect(resolveAdhocFolderDrop(FOLDERS, 5, {kind: 'folder', id: 7, zone: 'inside'}))
      .toEqual({move: {id: 5, parentId: 7, beforeId: null}});
  });

  it('resolveFolderDrop_onAllTasks_isTopLevel', () => {
    expect(resolveAdhocFolderDrop(FOLDERS, 2, {kind: 'all'}))
      .toEqual({move: {id: 2, parentId: null, beforeId: null}});
  });

  it('resolveFolderDrop_onNoFolder_explainsTopLevel', () => {
    expect(resolveAdhocFolderDrop(FOLDERS, 2, {kind: 'none'})).toEqual({errorKey: ADHOC_FOLDER_ERROR_TOP_LEVEL});
  });

  it('resolveFolderDrop_after_usesNextSiblingOrNull', () => {
    expect(resolveAdhocFolderDrop(FOLDERS, 6, {kind: 'folder', id: 1, zone: 'after'}))
      .toEqual({move: {id: 6, parentId: null, beforeId: 5}});
    expect(resolveAdhocFolderDrop(FOLDERS, 6, {kind: 'folder', id: 7, zone: 'after'}))
      .toEqual({move: {id: 6, parentId: null, beforeId: null}});
    // The moved folder itself is skipped as "next sibling".
    expect(resolveAdhocFolderDrop(FOLDERS, 5, {kind: 'folder', id: 1, zone: 'after'}))
      .toEqual({noop: true});
    expect(resolveAdhocFolderDrop(FOLDERS, 1, {kind: 'folder', id: 5, zone: 'after'}))
      .toEqual({move: {id: 1, parentId: null, beforeId: 7}});
  });

  it('resolveFolderDrop_before_usesTheTarget', () => {
    expect(resolveAdhocFolderDrop(FOLDERS, 7, {kind: 'folder', id: 1, zone: 'before'}))
      .toEqual({move: {id: 7, parentId: null, beforeId: 1}});
  });

  it('resolveFolderDrop_samePlace_isNoop', () => {
    expect(resolveAdhocFolderDrop(FOLDERS, 5, {kind: 'folder', id: 5, zone: 'before'})).toEqual({noop: true});
    expect(resolveAdhocFolderDrop(FOLDERS, 5, {kind: 'folder', id: 7, zone: 'before'})).toEqual({noop: true});
    expect(resolveAdhocFolderDrop(FOLDERS, 7, {kind: 'all'})).toEqual({noop: true});
    expect(resolveAdhocFolderDrop(FOLDERS, 4, {kind: 'folder', id: 1, zone: 'inside'})).toEqual({noop: true});
  });

  it('newFolderParent_level3_givesSibling', () => {
    expect(adhocNewFolderParentId(FOLDERS, null)).toBeNull();
    expect(adhocNewFolderParentId(FOLDERS, 1)).toBe(1);
    expect(adhocNewFolderParentId(FOLDERS, 2)).toBe(2);
    expect(adhocNewFolderParentId(FOLDERS, 3)).toBe(2);
    expect(adhocNewFolderParentId(FOLDERS, 99)).toBeNull();
  });

  it('folderPath_joinsWithChevron', () => {
    expect(adhocFolderPath(FOLDERS, 3)).toBe('Drift › Stalde › Stald 1');
    expect(adhocFolderPath(FOLDERS, 7)).toBe('Have');
    expect(adhocFolderPath(FOLDERS, null)).toBe('');
    expect(adhocFolderPath(FOLDERS, 99)).toBe('');
  });

  it('folderOptions_labelWithFullPath_inTreeOrder', () => {
    expect(adhocFolderOptions(FOLDERS).slice(0, 3)).toEqual([
      {id: 1, label: 'Drift', depth: 1},
      {id: 2, label: 'Drift › Stalde', depth: 2},
      {id: 3, label: 'Drift › Stalde › Stald 1', depth: 3},
    ]);
  });

  it('collapsedState_survivesThrowingStorage', () => {
    const getItem = vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('SecurityError');
    });
    const setItem = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('QuotaExceededError');
    });

    try {
      expect(readCollapsedAdhocFolderIds('adhoc-test')).toEqual([]);
      expect(() => writeCollapsedAdhocFolderIds('adhoc-test', [1, 2])).not.toThrow();
    } finally {
      getItem.mockRestore();
      setItem.mockRestore();
    }
  });

  it('readCollapsed_ignoresGarbage', () => {
    const key = 'adhoc-folder-tree-util-spec';
    localStorage.setItem(key, 'not json');
    expect(readCollapsedAdhocFolderIds(key)).toEqual([]);
    localStorage.setItem(key, '{"a":1}');
    expect(readCollapsedAdhocFolderIds(key)).toEqual([]);
    localStorage.setItem(key, '[1,"x",2.5,3]');
    expect(readCollapsedAdhocFolderIds(key)).toEqual([1, 3]);

    writeCollapsedAdhocFolderIds(key, [4, 5]);
    expect(readCollapsedAdhocFolderIds(key)).toEqual([4, 5]);
    localStorage.removeItem(key);
  });
});
