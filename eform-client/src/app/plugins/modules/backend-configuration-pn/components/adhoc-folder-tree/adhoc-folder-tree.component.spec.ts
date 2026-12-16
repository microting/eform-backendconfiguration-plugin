import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {By} from '@angular/platform-browser';
import {TranslateModule} from '@ngx-translate/core';
import {MatTooltip} from '@angular/material/tooltip';
import {AdhocFolderModel} from '../../models';
import {detectChanges} from '../../testing/detect-changes';
import {
  ADHOC_FOLDER_DRAG_TYPE,
  ADHOC_FOLDER_NAME_REQUIRED,
  ADHOC_TASKS_DRAG_TYPE,
  AdhocFolderSelection,
  AdhocFolderTreeComponent,
} from './adhoc-folder-tree.component';
import {ADHOC_FOLDER_ERROR_INTO_ITSELF, ADHOC_FOLDER_ERROR_TOO_DEEP} from './adhoc-folder-tree.util';

function folder(id: number, name: string, parentId: number | null, depth: number, count = 0): AdhocFolderModel {
  return {id, name, parentId, depth, sortOrder: id * 1024, openCount: count, openCountInclSub: count};
}

/** Drift (1) › Stalde (2) › Stald 1 (3); Kontor (5) › Arkiv (6). */
const FOLDERS: AdhocFolderModel[] = [
  folder(1, 'Drift', null, 1, 4),
  folder(2, 'Stalde', 1, 2, 3),
  folder(3, 'Stald 1', 2, 3, 2),
  folder(5, 'Kontor', null, 1),
  folder(6, 'Arkiv', 5, 2),
];

const STORAGE_KEY = 'adhoc-folder-tree-spec';

interface DragStub {
  dataTransfer: {types: string[]; getData: (t: string) => string; setData: ReturnType<typeof vi.fn>; dropEffect: string; effectAllowed: string};
  clientY: number;
  offsetY: number;
  preventDefault: ReturnType<typeof vi.fn>;
}

function drag(type: string, data: string, clientY = 20): DragStub {
  return {
    dataTransfer: {
      types: [type],
      getData: (t: string) => (t === type ? data : ''),
      setData: vi.fn(),
      dropEffect: 'none',
      effectAllowed: 'none',
    },
    clientY,
    offsetY: clientY,
    preventDefault: vi.fn(),
  };
}

describe('AdhocFolderTreeComponent', () => {
  let fixture: ComponentFixture<AdhocFolderTreeComponent>;
  let component: AdhocFolderTreeComponent;
  let tooltipShow: ReturnType<typeof vi.spyOn>;

  function render(inputs: Partial<AdhocFolderTreeComponent> = {}): void {
    fixture = TestBed.createComponent(AdhocFolderTreeComponent);
    component = fixture.componentInstance;
    fixture.componentRef.setInput('folders', inputs.folders ?? FOLDERS);
    fixture.componentRef.setInput('allCount', inputs.allCount ?? 9);
    fixture.componentRef.setInput('noFolderCount', inputs.noFolderCount ?? 5);
    fixture.componentRef.setInput('selection', inputs.selection ?? {folderId: null, noFolder: false});
    fixture.componentRef.setInput('canManage', inputs.canManage ?? true);
    fixture.componentRef.setInput('storageKey', STORAGE_KEY);
    detectChanges(fixture);
  }

  function setSelection(selection: AdhocFolderSelection): void {
    fixture.componentRef.setInput('selection', selection);
    detectChanges(fixture);
  }

  const q = (selector: string): HTMLElement | null => fixture.nativeElement.querySelector(selector);
  const rowEl = (id: number) => fixture.debugElement.query(By.css(`[data-folder-id="${id}"]`));
  const rowNames = (): string[] =>
    Array.from(fixture.nativeElement.querySelectorAll('[data-folder-id] .archive-folder-row__name'))
      .map((e: any) => e.textContent.trim());

  /** Gives a row a 40 px box so clientY picks the zone (jsdom has no layout). */
  function sized(id: number) {
    const de = rowEl(id);
    de.nativeElement.getBoundingClientRect = () => ({top: 0, height: 40, bottom: 40, left: 0, right: 300, width: 300});
    return de;
  }

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [AdhocFolderTreeComponent, TranslateModule.forRoot()]});
    // Focus tests move focus onto buttons with a matTooltip; jsdom cannot host the tooltip overlay, so it never shows.
    tooltipShow = vi.spyOn(MatTooltip.prototype, 'show').mockImplementation(() => undefined);
    localStorage.removeItem(STORAGE_KEY);
  });

  afterEach(() => {
    fixture?.destroy();
    tooltipShow.mockRestore();
    localStorage.removeItem(STORAGE_KEY);
  });

  it('renders_allTasks_folders_noFolder_withCounts', () => {
    render();

    expect(q('#adhocFolderAll .archive-folder-row__count').textContent.trim()).toBe('9');
    expect(q('#adhocFolderNone .archive-folder-row__count').textContent.trim()).toBe('5');
    expect(rowNames()).toEqual(['Drift', 'Stalde', 'Stald 1', 'Kontor', 'Arkiv']);
    expect(q('[data-folder-id="2"] .archive-folder-row__count').textContent.trim()).toBe('3');
    expect(q('[data-folder-id="3"] .archive-folder-row__icon').textContent.trim()).toBe('subdirectory_arrow_right');
    expect(q('[data-folder-id="2"]').getAttribute('style')).toContain('--adhoc-folder-depth: 1');
    // A chevron only on folders with children.
    expect(q('#adhocFolderToggle-1')).not.toBeNull();
    expect(q('#adhocFolderToggle-3')).toBeNull();
  });

  it('chevron_collapsesAndExpands_andPersists', () => {
    render();

    q('#adhocFolderToggle-1').click();
    detectChanges(fixture);
    expect(rowNames()).toEqual(['Drift', 'Kontor', 'Arkiv']);
    expect(JSON.parse(localStorage.getItem(STORAGE_KEY))).toEqual([1]);
    expect(q('#adhocFolderToggle-1').getAttribute('aria-expanded')).toBe('false');

    fixture.destroy();
    render();
    expect(rowNames()).toEqual(['Drift', 'Kontor', 'Arkiv']);

    q('#adhocFolderToggle-1').click();
    detectChanges(fixture);
    expect(rowNames()).toEqual(['Drift', 'Stalde', 'Stald 1', 'Kontor', 'Arkiv']);
    expect(JSON.parse(localStorage.getItem(STORAGE_KEY))).toEqual([]);
  });

  it('foldAll_collapsesEveryParent_expandAllClears', () => {
    render();

    q('#adhocFolderCollapseAll').click();
    detectChanges(fixture);
    expect(rowNames()).toEqual(['Drift', 'Kontor']);
    expect(JSON.parse(localStorage.getItem(STORAGE_KEY)).sort()).toEqual([1, 2, 5]);

    q('#adhocFolderExpandAll').click();
    detectChanges(fixture);
    expect(rowNames().length).toBe(5);
  });

  it('selectingAFolder_emitsSelection', () => {
    render();
    const emitted: AdhocFolderSelection[] = [];
    component.selectionChange.subscribe((s) => emitted.push(s));

    (q('[data-folder-id="2"] .archive-folder-row__main') as HTMLButtonElement).click();
    (q('#adhocFolderNone .archive-folder-row__main') as HTMLButtonElement).click();
    (q('#adhocFolderAll .archive-folder-row__main') as HTMLButtonElement).click();

    expect(emitted).toEqual([
      {folderId: 2, noFolder: false},
      {folderId: null, noFolder: true},
      {folderId: null, noFolder: false},
    ]);
  });

  it('selectedSubfolder_unfoldsItsParent', () => {
    localStorage.setItem(STORAGE_KEY, JSON.stringify([1, 2]));
    render();
    expect(rowNames()).toEqual(['Drift', 'Kontor', 'Arkiv']);

    setSelection({folderId: 3, noFolder: false});

    expect(rowNames()).toEqual(['Drift', 'Stalde', 'Stald 1', 'Kontor', 'Arkiv']);
    expect(q('[data-folder-id="3"]').classList).toContain('archive-folder-row--selected');
  });

  it('collapsedState_survivesThrowingStorage', () => {
    const getItem = vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('SecurityError');
    });
    const setItem = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('SecurityError');
    });
    try {
      render();
      q('#adhocFolderToggle-1').click();
      detectChanges(fixture);
      expect(rowNames()).toEqual(['Drift', 'Kontor', 'Arkiv']);
    } finally {
      getItem.mockRestore();
      setItem.mockRestore();
    }
  });

  it('nonManager_seesNoPencilNoDeleteNoNewFolder_andRowsNotDraggable', () => {
    render({canManage: false});

    expect(q('#adhocFolderRename-1')).toBeNull();
    expect(q('#adhocFolderDelete-1')).toBeNull();
    expect(q('#adhocNewFolderBtn')).toBeNull();
    expect(q('[data-folder-id="1"]').getAttribute('draggable')).toBeNull();
    // Folding still works read-only.
    expect(q('#adhocFolderToggle-1')).not.toBeNull();
  });

  it('manager rows are draggable and carry the folder payload', () => {
    render();
    expect(q('[data-folder-id="1"]').getAttribute('draggable')).toBe('true');

    const event = drag('', '');
    rowEl(2).triggerEventHandler('dragstart', event);

    expect(event.dataTransfer.setData).toHaveBeenCalledWith(ADHOC_FOLDER_DRAG_TYPE, '2');
    expect(event.dataTransfer.effectAllowed).toBe('move');
  });

  it('newFolder_label_usesSelectedPath_orTopLevel', () => {
    render();
    expect(component.newFolderParentId).toBeNull();
    expect(q('#adhocNewFolderBtn').textContent).toContain('New top-level folder');

    setSelection({folderId: 2, noFolder: false});
    expect(component.newFolderParentPath).toBe('Drift › Stalde');
    expect(q('#adhocNewFolderBtn').textContent).toContain('New folder in');

    setSelection({folderId: null, noFolder: true});
    expect(component.newFolderParentId).toBeNull();
  });

  it('newFolder_underLevel3_emitsItsParent', () => {
    render({selection: {folderId: 3, noFolder: false}});
    const created: any[] = [];
    component.createFolder.subscribe((e) => created.push(e));

    component.startCreate();
    detectChanges(fixture);
    component.newName = '  Stald 2  ';
    (q('#adhocNewFolderCreateBtn') as HTMLButtonElement).click();

    expect(created).toEqual([{name: 'Stald 2', parentId: 2}]);
    expect(component.creating).toBe(false);
  });

  it('newFolder_empty_showsError', () => {
    render();
    const created: any[] = [];
    component.createFolder.subscribe((e) => created.push(e));

    component.startCreate();
    component.newName = '   ';
    component.submitCreate();
    detectChanges(fixture);

    expect(created).toEqual([]);
    expect(component.error).toEqual({key: ADHOC_FOLDER_NAME_REQUIRED});
    expect(q('#adhocFolderTree .alert--error').textContent).toContain(ADHOC_FOLDER_NAME_REQUIRED);
    expect(component.creating).toBe(true);
  });

  it('rename_enter_emits_trimmed', () => {
    render();
    const renamed: any[] = [];
    component.renameFolder.subscribe((e) => renamed.push(e));

    (q('#adhocFolderRename-2') as HTMLButtonElement).click();
    detectChanges(fixture);
    expect(q('#adhocFolderRenameInput-2')).not.toBeNull();
    component.editName = ' Stald nord ';
    component.onRenameKeydown(new KeyboardEvent('keydown', {key: 'Enter'}), FOLDERS[1]);
    detectChanges(fixture);

    expect(renamed).toEqual([{id: 2, name: 'Stald nord'}]);
    expect(q('#adhocFolderRenameInput-2')).toBeNull();
  });

  it('rename_unchanged_emitsNothing', () => {
    render();
    const renamed: any[] = [];
    component.renameFolder.subscribe((e) => renamed.push(e));

    component.startRename(FOLDERS[1]);
    component.onRenameBlur(FOLDERS[1]);

    expect(renamed).toEqual([]);
    expect(component.editingId).toBeNull();
  });

  it('rename_escapeThenBlur_doesNotSave', () => {
    render();
    const renamed: any[] = [];
    component.renameFolder.subscribe((e) => renamed.push(e));

    component.startRename(FOLDERS[1]);
    component.editName = 'Ændret';
    component.onRenameKeydown(new KeyboardEvent('keydown', {key: 'Escape'}), FOLDERS[1]);
    component.onRenameBlur(FOLDERS[1]);

    expect(renamed).toEqual([]);
    expect(component.editingId).toBeNull();
  });

  it('rename_empty_showsErrorAndStaysOpen', () => {
    render();
    const renamed: any[] = [];
    component.renameFolder.subscribe((e) => renamed.push(e));

    component.startRename(FOLDERS[1]);
    component.editName = '  ';
    component.onRenameKeydown(new KeyboardEvent('keydown', {key: 'Enter'}), FOLDERS[1]);
    component.onRenameBlur(FOLDERS[1]);
    detectChanges(fixture);

    expect(renamed).toEqual([]);
    expect(component.error).toEqual({key: ADHOC_FOLDER_NAME_REQUIRED});
    expect(component.editingId).toBe(2);
    expect(q('#adhocFolderRenameInput-2')).not.toBeNull();
  });

  it('folderDrop_inside_emitsMove', () => {
    render();
    const moves: any[] = [];
    component.moveFolder.subscribe((e) => moves.push(e));

    const over = drag(ADHOC_FOLDER_DRAG_TYPE, '6', 20);
    sized(1).triggerEventHandler('dragover', over);
    detectChanges(fixture);
    expect(over.preventDefault).toHaveBeenCalled();
    expect(q('[data-folder-id="1"]').classList).toContain('archive-folder-row--drop');

    sized(1).triggerEventHandler('drop', drag(ADHOC_FOLDER_DRAG_TYPE, '6', 20));
    expect(moves).toEqual([{id: 6, parentId: 1, beforeId: null}]);
  });

  it('folderDrop_beforeAndAfter_showTheLineAndMoveBetween', () => {
    render();
    const moves: any[] = [];
    component.moveFolder.subscribe((e) => moves.push(e));

    sized(5).triggerEventHandler('dragover', drag(ADHOC_FOLDER_DRAG_TYPE, '6', 2));
    detectChanges(fixture);
    expect(q('[data-folder-id="5"]').classList).toContain('adhoc-folder-row--drop-before');

    sized(5).triggerEventHandler('drop', drag(ADHOC_FOLDER_DRAG_TYPE, '6', 2));
    sized(1).triggerEventHandler('drop', drag(ADHOC_FOLDER_DRAG_TYPE, '6', 38));

    expect(moves).toEqual([
      {id: 6, parentId: null, beforeId: 5},
      {id: 6, parentId: null, beforeId: 5},
    ]);
  });

  it('folderDrop_invalid_showsErrorAndEmitsNothing', () => {
    render();
    const moves: any[] = [];
    component.moveFolder.subscribe((e) => moves.push(e));

    sized(5).triggerEventHandler('drop', drag(ADHOC_FOLDER_DRAG_TYPE, '5', 20));
    detectChanges(fixture);
    expect(component.error).toEqual({key: ADHOC_FOLDER_ERROR_INTO_ITSELF});
    expect(q('#adhocFolderTree .alert--error')).not.toBeNull();

    // Drift has two levels below it; inside the level-2 "Arkiv" it would reach a fourth level.
    sized(6).triggerEventHandler('drop', drag(ADHOC_FOLDER_DRAG_TYPE, '1', 20));
    expect(component.error).toEqual({key: ADHOC_FOLDER_ERROR_TOO_DEEP, params: {name: 'Drift'}});

    expect(moves).toEqual([]);
  });

  it('folderDrop_onAllTasks_makesItTopLevel', () => {
    render();
    const moves: any[] = [];
    component.moveFolder.subscribe((e) => moves.push(e));

    fixture.debugElement.query(By.css('#adhocFolderAll')).triggerEventHandler('drop', drag(ADHOC_FOLDER_DRAG_TYPE, '2'));

    expect(moves).toEqual([{id: 2, parentId: null, beforeId: null}]);
  });

  it('nonManager_folderDragOver_isNotAccepted', () => {
    render({canManage: false});
    const over = drag(ADHOC_FOLDER_DRAG_TYPE, '6');
    sized(1).triggerEventHandler('dragover', over);
    expect(over.preventDefault).not.toHaveBeenCalled();
  });

  it('taskDrop_onFolder_emitsTasksDropped', () => {
    render({canManage: false});
    const drops: any[] = [];
    component.tasksDropped.subscribe((e) => drops.push(e));

    const over = drag(ADHOC_TASKS_DRAG_TYPE, '11,12', 2);
    sized(2).triggerEventHandler('dragover', over);
    detectChanges(fixture);
    expect(over.preventDefault).toHaveBeenCalled();
    // Tasks always land inside: no before/after line.
    expect(q('[data-folder-id="2"]').classList).toContain('archive-folder-row--drop');

    sized(2).triggerEventHandler('drop', drag(ADHOC_TASKS_DRAG_TYPE, '11,12', 2));
    expect(drops).toEqual([{folderId: 2}]);
  });

  it('taskDrop_onNoFolder_emitsNull', () => {
    render();
    const drops: any[] = [];
    component.tasksDropped.subscribe((e) => drops.push(e));

    fixture.debugElement.query(By.css('#adhocFolderNone')).triggerEventHandler('drop', drag(ADHOC_TASKS_DRAG_TYPE, '11'));

    expect(drops).toEqual([{folderId: null}]);
  });

  it('taskDrop_onAllTasks_isIgnored', () => {
    render();
    const drops: any[] = [];
    component.tasksDropped.subscribe((e) => drops.push(e));

    const over = drag(ADHOC_TASKS_DRAG_TYPE, '11');
    const all = fixture.debugElement.query(By.css('#adhocFolderAll'));
    all.triggerEventHandler('dragover', over);
    all.triggerEventHandler('drop', drag(ADHOC_TASKS_DRAG_TYPE, '11'));

    expect(over.preventDefault).not.toHaveBeenCalled();
    expect(drops).toEqual([]);
  });

  it('moveMenu_listsTopLevelAndEveryOtherFolder_butNotItsOwnSubtree', () => {
    render();

    (q('#adhocFolderMove-1') as HTMLButtonElement).click();
    detectChanges(fixture);

    expect(q('#adhocFolderMovePanel-1')).not.toBeNull();
    const values = Array.from(fixture.nativeElement.querySelectorAll('#adhocFolderMoveSelect-1 option'))
      .map((o: any) => o.value);
    expect(values).toEqual(['all', 'before:5', 'inside:5', 'before:6', 'inside:6']);
  });

  it('moveMenu_emitsTheResolvedMove', () => {
    render();
    const moves: any[] = [];
    component.moveFolder.subscribe((e) => moves.push(e));

    component.startMove(FOLDERS[4]); // Arkiv, under Kontor
    component.moveChoice = 'before:1';
    component.confirmMove(FOLDERS[4]);
    expect(moves).toEqual([{id: 6, parentId: null, beforeId: 1}]);
    expect(component.movingId).toBeNull();

    component.startMove(FOLDERS[3]); // Kontor
    component.moveChoice = 'all';
    component.confirmMove(FOLDERS[3]); // already top level and last: nothing to send
    expect(moves.length).toBe(1);
    expect(component.movingId).toBeNull();
  });

  it('moveMenu_refusal_showsErrorAndKeepsThePicker', () => {
    render();
    const moves: any[] = [];
    component.moveFolder.subscribe((e) => moves.push(e));

    component.startMove(FOLDERS[3]); // Kontor has a subfolder: inside the level-2 "Stalde" would be level 4
    component.moveChoice = 'inside:2';
    component.confirmMove(FOLDERS[3]);
    detectChanges(fixture);

    expect(moves).toEqual([]);
    expect(component.error).toEqual({key: ADHOC_FOLDER_ERROR_TOO_DEEP, params: {name: 'Kontor'}});
    expect(q('#adhocFolderMovePanel-5')).not.toBeNull();

    component.cancelMove();
    detectChanges(fixture);
    expect(q('#adhocFolderMovePanel-5')).toBeNull();
  });

  it('moveMenu_escapeFromAnyControl_closesAndReturnsFocusToTheMoveButton', async () => {
    render();
    for (const control of ['#adhocFolderMoveSelect-1', '#adhocFolderMoveConfirm-1', '#adhocFolderMoveCancel-1']) {
      (q('#adhocFolderMove-1') as HTMLButtonElement).click();
      detectChanges(fixture);
      q(control).dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true, cancelable: true}));
      detectChanges(fixture);

      expect(q('#adhocFolderMovePanel-1'), control).toBeNull();
      await new Promise((resolve) => setTimeout(resolve));
      expect(document.activeElement, control).toBe(q('#adhocFolderMove-1'));
    }
  });

  it('moveMenu_confirmAndCancel_returnFocusToTheMoveButton', async () => {
    render();
    (q('#adhocFolderMove-6') as HTMLButtonElement).click();
    detectChanges(fixture);
    component.moveChoice = 'before:1';
    (q('#adhocFolderMoveConfirm-6') as HTMLButtonElement).click();
    detectChanges(fixture);
    await new Promise((resolve) => setTimeout(resolve));
    expect(document.activeElement).toBe(q('#adhocFolderMove-6'));

    (q('#adhocFolderMove-6') as HTMLButtonElement).click();
    detectChanges(fixture);
    (q('#adhocFolderMoveCancel-6') as HTMLButtonElement).click();
    detectChanges(fixture);
    await new Promise((resolve) => setTimeout(resolve));
    expect(document.activeElement).toBe(q('#adhocFolderMove-6'));
  });

  it('nonManager_hasNoMoveButton', () => {
    render({canManage: false});
    expect(q('#adhocFolderMove-1')).toBeNull();
  });

  it('folderNames_areNeverWrappedInBold', () => {
    render({selection: {folderId: 2, noFolder: false}});

    expect(fixture.nativeElement.querySelectorAll('.archive-folder-row b, .archive-folder-row strong').length).toBe(0);
  });
});
