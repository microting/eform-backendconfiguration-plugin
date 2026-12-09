import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {of} from 'rxjs';
import {NO_ERRORS_SCHEMA} from '@angular/core';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {By} from '@angular/platform-browser';
import {TranslateModule} from '@ngx-translate/core';
import {AdhocTaskModel, AdhocTaskStatus} from '../../../../models';
import {AdhocStateService} from '../store';
import {detectChanges} from '../../../../testing/detect-changes';
import {AdhocTableComponent} from './adhoc-table.component';
import {ADHOC_TASKS_DRAG_TYPE} from '../../../../components/adhoc-folder-tree/adhoc-folder-tree.component';

function task(id: number, overrides: Partial<AdhocTaskModel> = {}): AdhocTaskModel {
  return {
    id,
    title: `Task ${id}`,
    propertyId: 1,
    areaId: 10,
    tagIds: [],
    executionRule: 0,
    assignedWorkerIds: [],
    completed: false,
    archived: false,
    comments: [],
    status: AdhocTaskStatus.New,
    deadlineState: 'none',
    folderId: null,
    folderPath: null,
    ...overrides,
  } as AdhocTaskModel;
}

describe('AdhocTableComponent', () => {
  let fixture: ComponentFixture<AdhocTableComponent>;
  let component: AdhocTableComponent;
  let state: any;

  function render(tasks: AdhocTaskModel[], canManage = true, selectedIds: number[] = []): void {
    fixture = TestBed.createComponent(AdhocTableComponent);
    component = fixture.componentInstance;
    fixture.componentRef.setInput('tasks', tasks);
    fixture.componentRef.setInput('canManage', canManage);
    fixture.componentRef.setInput('selectedIds', new Set(selectedIds));
    detectChanges(fixture);
  }

  const q = (sel: string): HTMLElement | null => fixture.nativeElement.querySelector(sel);
  const rows = (): HTMLElement[] => Array.from(fixture.nativeElement.querySelectorAll('tr.adhoc-task-row'));

  beforeEach(() => {
    state = {
      properties: [{id: 1, name: 'Example Farm A/S'}],
      tags: [{id: 5, name: 'Vedligehold', isUserTag: false}],
      currentPagination: {sort: 'smart', isSortDsc: false},
      getAreasForProperty: vi.fn().mockReturnValue(of([])),
      getWorkersForProperty: vi.fn().mockReturnValue(of([])),
      getCachedAreas: vi.fn().mockReturnValue([{id: 10, propertyId: 1, name: 'Stald 1'}]),
      getCachedWorkers: vi.fn().mockReturnValue([{workerId: 100, displayName: 'Jane Doe', propertyIds: [1]}]),
      onSortTable: vi.fn(),
    };
    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot()],
      providers: [{provide: AdhocStateService, useValue: state}],
      schemas: [NO_ERRORS_SCHEMA],
    });
  });

  afterEach(() => fixture?.destroy());

  it('columns_inMockupOrder', () => {
    render([task(1)]);
    const headers = Array.from(fixture.nativeElement.querySelectorAll('thead th')).map((th: any) => th.className);
    expect(headers).toEqual(['col-select', 'col-title', 'col-folder', 'col-property', 'col-assigned', 'col-deadline', 'col-status', 'col-actions']);
    expect(q('#adhocTaskTable').classList).toContain('table');
  });

  it('checkboxes_onlyForManagers', () => {
    render([task(1)], false);
    expect(q('.col-select')).toBeNull();
    expect(rows()[0].getAttribute('draggable')).toBeNull();
    fixture.destroy();

    render([task(1)], true);
    expect(q('#adhocSelectAll')).not.toBeNull();
    expect(q('#adhocSelect-1')).not.toBeNull();
    expect(rows()[0].getAttribute('draggable')).toBe('true');
  });

  it('headerCheckbox_selectsThePage', () => {
    render([task(1), task(2)], true, [1]);
    const emitted: Set<number>[] = [];
    component.selectionChange.subscribe((s) => emitted.push(s));

    expect(component.someSelected).toBe(true);
    component.toggleAll(true);
    component.toggleAll(false);
    component.toggle(2);

    expect([...emitted[0]]).toEqual([1, 2]);
    expect([...emitted[1]]).toEqual([]);
    expect([...emitted[2]].sort()).toEqual([1, 2]);
  });

  it('rowClick_viewsTask_butNotFromCheckboxOrLinkOrMenu', () => {
    render([task(1, {folderId: 4, folderPath: 'Drift › Stalde'})]);
    const viewed: AdhocTaskModel[] = [];
    component.viewTask.subscribe((t) => viewed.push(t));

    (q('tr.adhoc-task-row .col-title') as HTMLElement).click();
    expect(viewed.length).toBe(1);

    (q('tr.adhoc-task-row td.col-select') as HTMLElement).click();
    (q('#adhocFolderLink-1') as HTMLElement).click();
    (q('tr.adhoc-task-row td.col-actions') as HTMLElement).click();
    expect(viewed.length).toBe(1);

    const row = rows()[0];
    row.dispatchEvent(new KeyboardEvent('keydown', {key: 'Enter', bubbles: true}));
    expect(viewed.length).toBe(2);
  });

  it('folderLink_emitsFolderId', () => {
    render([task(1, {folderId: 4, folderPath: 'Drift › Stalde'})]);
    const folders: number[] = [];
    component.folderLinkClick.subscribe((id) => folders.push(id));

    expect(q('#adhocFolderLink-1').textContent).toContain('Drift › Stalde');
    (q('#adhocFolderLink-1') as HTMLElement).click();

    expect(folders).toEqual([4]);
  });

  it('noFolder_showsUdenMappe', () => {
    render([task(1)]);
    expect(q('#adhocFolderLink-1')).toBeNull();
    expect(q('td.col-folder .helper-text').textContent).toContain('No folder');
  });

  it('cells show property with area, assignee, deadline and status chips', () => {
    render([task(1, {
      urgent: true,
      tagIds: [5],
      assignedWorkerIds: [100],
      deadlineState: 'overdue',
      deadlineDate: '2026-12-05',
      status: AdhocTaskStatus.InProgress,
    })]);

    expect(q('td.col-title b').textContent).toBe('Task 1');
    expect(q('td.col-title .badge-error').textContent).toContain('Urgent');
    expect(q('td.col-title .tag').textContent).toBe('Vedligehold');
    expect(q('td.col-property').textContent).toContain('Example Farm A/S');
    expect(q('td.col-property .cell-sub').textContent).toBe('Stald 1');
    expect(q('td.col-assigned').textContent.trim()).toBe('Jane Doe');
    expect(q('td.col-deadline .badge-error').textContent).toContain('Overdue');
    expect(q('td.col-deadline .badge-error').textContent).toContain('05.12');
    expect(q('td.col-status .status-chip--info').textContent).toContain('In progress');
  });

  it('commentCount_shownWhenAboveZero', () => {
    render([task(1, {commentCount: 3}), task(2, {commentCount: 0})]);
    const counts = fixture.nativeElement.querySelectorAll('.adhoc-comment-count');
    expect(counts.length).toBe(1);
    expect(counts[0].textContent).toContain('3');
  });

  it('completeMenuItem_onlyOnNewAndInProgress', () => {
    render([]);
    expect(component.canComplete(task(1, {status: AdhocTaskStatus.New}))).toBe(true);
    expect(component.canComplete(task(1, {status: AdhocTaskStatus.InProgress}))).toBe(true);
    expect(component.canComplete(task(1, {status: AdhocTaskStatus.ToDistribute}))).toBe(false);
    expect(component.canComplete(task(1, {status: AdhocTaskStatus.Done, completed: true}))).toBe(false);
    expect(component.canComplete(task(1, {status: AdhocTaskStatus.Archived, archived: true}))).toBe(false);
    expect(component.canComplete(task(1, {status: undefined}))).toBe(true);
    expect(component.canComplete(task(1, {status: undefined, completed: true}))).toBe(false);
  });

  it('archiveItem_onlyOnDoneRows', () => {
    render([]);
    expect(component.canArchive(task(1, {status: AdhocTaskStatus.Done, completed: true}))).toBe(true);
    expect(component.canArchive(task(1, {status: AdhocTaskStatus.New}))).toBe(false);
    expect(component.canArchive(task(1, {status: AdhocTaskStatus.InProgress}))).toBe(false);
    expect(component.canArchive(task(1, {status: AdhocTaskStatus.ToDistribute}))).toBe(false);
    expect(component.canArchive(task(1, {status: AdhocTaskStatus.Archived, archived: true}))).toBe(false);
    // Legacy rows without a status: completed and not archived.
    expect(component.canArchive(task(1, {status: undefined, completed: true}))).toBe(true);
    expect(component.canArchive(task(1, {status: undefined, completed: true, archived: true}))).toBe(false);
  });

  it('archiveItem_emitsTheRow', async () => {
    const done = task(2, {status: AdhocTaskStatus.Done, completed: true});
    render([task(1), done]);
    const emitted: AdhocTaskModel[] = [];
    component.archiveTask.subscribe((t) => emitted.push(t));

    const openMenu = async (i: number) => {
      (q(`#adhocActionMenu-${i}`) as HTMLButtonElement).click();
      detectChanges(fixture);
      await fixture.whenStable();
    };
    await openMenu(0);
    expect(document.querySelector('#adhocArchiveBtn-0')).toBeNull();
    expect(document.querySelector('#adhocCompleteBtn-0')).not.toBeNull();
    document.body.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape'}));
    (document.querySelector('#adhocCompleteBtn-0') as HTMLElement)?.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true}));
    detectChanges(fixture);
    await fixture.whenStable();

    await openMenu(1);
    const item = document.querySelector('#adhocArchiveBtn-1') as HTMLButtonElement;
    expect(item).not.toBeNull();
    item.click();
    expect(emitted).toEqual([done]);
  });

  it('dragOfSelectedRow_carriesAllSelectedIds_unselectedRow_carriesOnlyItself', () => {
    render([task(1), task(2), task(3)], true, [1, 3]);
    const dragged: number[][] = [];
    component.rowDragStart.subscribe((ids) => dragged.push(ids));
    const dataTransfer = () => ({setData: vi.fn(), setDragImage: vi.fn(), effectAllowed: 'none'});
    const rowDe = (id: number) => fixture.debugElement.query(By.css(`tr[data-task-id="${id}"]`));

    const first = {dataTransfer: dataTransfer(), preventDefault: vi.fn()};
    rowDe(3).triggerEventHandler('dragstart', first);
    const second = {dataTransfer: dataTransfer(), preventDefault: vi.fn()};
    rowDe(2).triggerEventHandler('dragstart', second);

    expect(dragged).toEqual([[1, 3], [2]]);
    expect(first.dataTransfer.setData).toHaveBeenCalledWith(ADHOC_TASKS_DRAG_TYPE, '1,3');
    expect(first.dataTransfer.effectAllowed).toBe('move');
    expect(first.dataTransfer.setDragImage).toHaveBeenCalled();
  });

  it('a non-manager cannot start a row drag', () => {
    render([task(1)], false);
    const dragged: number[][] = [];
    component.rowDragStart.subscribe((ids) => dragged.push(ids));
    const event = {dataTransfer: {setData: vi.fn()}, preventDefault: vi.fn()};

    fixture.debugElement.query(By.css('tr[data-task-id="1"]')).triggerEventHandler('dragstart', event);

    expect(event.preventDefault).toHaveBeenCalled();
    expect(dragged).toEqual([]);
  });

  it('empty_showsNoTasksInFolder', () => {
    render([]);
    expect(q('#adhocNoTasks').textContent).toContain('No tasks in the folder.');
    expect(q('#adhocNoTasks').getAttribute('colspan')).toBe('8');
  });

  it('sortable headers: Opgave and Udfør senest only', () => {
    render([task(1)]);
    let updates = 0;
    component.updateTable.subscribe(() => updates++);

    (q('#adhocSortTitle') as HTMLElement).click();
    (q('#adhocSortDeadline') as HTMLElement).click();

    expect(state.onSortTable).toHaveBeenNthCalledWith(1, 'Title');
    expect(state.onSortTable).toHaveBeenNthCalledWith(2, 'Deadline');
    expect(updates).toBe(2);
    expect(fixture.nativeElement.querySelectorAll('.table-sort-btn').length).toBe(2);
  });

  it('rows_haveNoStripeClass', () => {
    render([task(1), task(2), task(3)]);
    for (const row of rows()) {
      expect(row.className.trim()).toBe('adhoc-task-row');
    }
  });
});
