import {Component, EventEmitter, Input, OnChanges, Output, SimpleChanges, inject} from '@angular/core';
import {NgFor, NgIf} from '@angular/common';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {MatIcon} from '@angular/material/icon';
import {MatIconButton} from '@angular/material/button';
import {MatTooltip} from '@angular/material/tooltip';
import {MatMenu, MatMenuItem, MatMenuTrigger} from '@angular/material/menu';
import {MatCheckbox} from '@angular/material/checkbox';
import {AdhocTaskModel, AdhocTaskStatus} from '../../../../models';
import {ADHOC_TASKS_DRAG_TYPE} from '../../../../components/adhoc-folder-tree/adhoc-folder-tree.component';
import {AdhocStateService} from '../store';
import {
  AdhocChip,
  adhocAssigneeText,
  adhocDeadlineChip,
  adhocEffectiveStatus,
  adhocStatusChip,
  resolveAreaName,
  resolvePropertyName,
  resolveTagNames,
} from '../../adhoc-display.util';

/**
 * The Adhoc list (M6 Web 1): a plain workspace `table.table` so whole rows can be native drag sources for the folder
 * tree (the Archive precedent; mtx-grid exposes no row attributes). Columns: selection (managers), Opgave, Mappe,
 * Ejendom, Tildelt, Udfør senest, Status and the row menu. Selection lives in the container; the table only reports
 * changes. Every row looks the same (no striping) — the styling is the workspace `.table` plus `_adhoc.scss`.
 */
@Component({
  selector: 'app-adhoc-table',
  imports: [NgIf, NgFor, TranslatePipe, MatIcon, MatIconButton, MatTooltip, MatMenu, MatMenuItem, MatMenuTrigger, MatCheckbox],
  templateUrl: './adhoc-table.component.html',
})
export class AdhocTableComponent implements OnChanges {
  private translateService = inject(TranslateService);
  private adhocStateService = inject(AdhocStateService);

  @Input() tasks: AdhocTaskModel[] = [];
  /** Managers get the checkboxes and draggable rows. */
  @Input() canManage = false;
  @Input() selectedIds: ReadonlySet<number> = new Set();
  @Output() selectionChange = new EventEmitter<Set<number>>();
  /** The ids a row drag carries: every selected row when the dragged row is selected, else just that row. */
  @Output() rowDragStart = new EventEmitter<number[]>();
  @Output() rowDragEnd = new EventEmitter<void>();
  @Output() folderLinkClick = new EventEmitter<number>();
  @Output() updateTable: EventEmitter<void> = new EventEmitter<void>();
  @Output() viewTask: EventEmitter<AdhocTaskModel> = new EventEmitter<AdhocTaskModel>();
  @Output() editTask: EventEmitter<AdhocTaskModel> = new EventEmitter<AdhocTaskModel>();
  @Output() copyTask: EventEmitter<AdhocTaskModel> = new EventEmitter<AdhocTaskModel>();
  @Output() deleteTask: EventEmitter<AdhocTaskModel> = new EventEmitter<AdhocTaskModel>();
  @Output() completeTask: EventEmitter<AdhocTaskModel> = new EventEmitter<AdhocTaskModel>();
  @Output() archiveTask: EventEmitter<AdhocTaskModel> = new EventEmitter<AdhocTaskModel>();

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['tasks']) {
      this.loadReferenceDataForVisibleRows();
    }
  }

  /** Areas and workers for every property on the page (cached - see AdhocStateService). */
  private loadReferenceDataForVisibleRows(): void {
    const propertyIds = Array.from(new Set((this.tasks ?? []).map((t) => t.propertyId)));
    for (const propertyId of propertyIds) {
      this.adhocStateService.getAreasForProperty(propertyId).subscribe();
      this.adhocStateService.getWorkersForProperty(propertyId).subscribe();
    }
  }

  // -----------------------------------------------------------------
  // Cells
  // -----------------------------------------------------------------

  propertyNameFor(task: AdhocTaskModel): string {
    return resolvePropertyName(this.adhocStateService.properties, task.propertyId);
  }

  areaNameFor(task: AdhocTaskModel): string {
    return resolveAreaName(this.adhocStateService.getCachedAreas(task.propertyId), task.areaId);
  }

  tagNamesFor(task: AdhocTaskModel): string[] {
    return resolveTagNames(this.adhocStateService.tags, task.tagIds);
  }

  assigneeTextFor(task: AdhocTaskModel): string {
    return adhocAssigneeText(task, this.adhocStateService.getCachedWorkers(task.propertyId),
      this.translateService.instant('Everyone'));
  }

  deadlineChipFor(task: AdhocTaskModel): AdhocChip {
    return adhocDeadlineChip(task);
  }

  statusChipFor(task: AdhocTaskModel): AdhocChip {
    return adhocStatusChip(task);
  }

  /** The chip's text: the translated label, then the date/time suffix. */
  chipText(chip: AdhocChip): string {
    return [chip.labelKey ? this.translateService.instant(chip.labelKey) : '', chip.suffix ?? '']
      .filter((part) => !!part)
      .join(' ');
  }

  commentCountFor(task: AdhocTaskModel): number {
    return task.commentCount ?? task.comments?.length ?? 0;
  }

  /** "Udfør opgave" only on open tasks (Ny, I gang); legacy rows by their flags. */
  canComplete(task: AdhocTaskModel): boolean {
    const status = adhocEffectiveStatus(task);
    return status === AdhocTaskStatus.New || status === AdhocTaskStatus.InProgress;
  }

  /** "Arkivér opgave" only on Udført rows (legacy rows: completed and not archived). */
  canArchive(task: AdhocTaskModel): boolean {
    return adhocEffectiveStatus(task) === AdhocTaskStatus.Done;
  }

  // -----------------------------------------------------------------
  // Sorting (Opgave and Udfør senest only; the default is the smart order)
  // -----------------------------------------------------------------

  sortIcon(column: string): string | null {
    const p = this.adhocStateService.currentPagination;
    if (!p || p.sort !== column) {
      return null;
    }
    return p.isSortDsc ? 'arrow_downward' : 'arrow_upward';
  }

  sortBy(column: string): void {
    this.adhocStateService.onSortTable(column);
    this.updateTable.emit();
  }

  // -----------------------------------------------------------------
  // Selection
  // -----------------------------------------------------------------

  isSelected(id: number): boolean {
    return this.selectedIds.has(id);
  }

  get allSelected(): boolean {
    return this.tasks.length > 0 && this.tasks.every((t) => this.selectedIds.has(t.id));
  }

  get someSelected(): boolean {
    return !this.allSelected && this.tasks.some((t) => this.selectedIds.has(t.id));
  }

  toggle(id: number): void {
    const next = new Set(this.selectedIds);
    if (!next.delete(id)) {
      next.add(id);
    }
    this.selectionChange.emit(next);
  }

  /** The header checkbox selects or clears the current page. */
  toggleAll(checked: boolean): void {
    this.selectionChange.emit(checked ? new Set(this.tasks.map((t) => t.id)) : new Set());
  }

  // -----------------------------------------------------------------
  // Row click, keyboard and drag
  // -----------------------------------------------------------------

  onRowKey(event: KeyboardEvent, task: AdhocTaskModel): void {
    // Only the row itself: Enter/Space on a checkbox, link or menu button inside keeps its own meaning.
    if (event.target !== event.currentTarget) {
      return;
    }
    event.preventDefault();
    this.viewTask.emit(task);
  }

  /** Only rendered for rows with a folder. */
  onFolderLink(task: AdhocTaskModel): void {
    this.folderLinkClick.emit(task.folderId);
  }

  onDragStart(event: DragEvent, task: AdhocTaskModel): void {
    if (!this.canManage) {
      event.preventDefault();
      return;
    }
    const ids = this.selectedIds.has(task.id)
      ? this.tasks.filter((t) => this.selectedIds.has(t.id)).map((t) => t.id)
      : [task.id];
    const dt = event.dataTransfer;
    if (dt) {
      dt.setData(ADHOC_TASKS_DRAG_TYPE, ids.join(','));
      // Firefox only starts a drag with data set.
      dt.setData('text/plain', ids.join(','));
      dt.effectAllowed = 'move';
      this.setDragImage(dt, ids.length);
    }
    this.rowDragStart.emit(ids);
  }

  /** "{n} opgaver" as the drag ghost, from an off-screen element removed right after the browser snapshots it. */
  private setDragImage(dt: DataTransfer, count: number): void {
    if (typeof dt.setDragImage !== 'function') {
      return;
    }
    const ghost = document.createElement('div');
    ghost.className = 'adhoc-drag-image';
    ghost.textContent = this.translateService.instant('{{count}} tasks', {count});
    document.body.appendChild(ghost);
    dt.setDragImage(ghost, 0, 0);
    setTimeout(() => ghost.remove());
  }

  trackById(_: number, task: AdhocTaskModel): number {
    return task.id;
  }
}
