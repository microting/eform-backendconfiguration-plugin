import {Component, EventEmitter, Input, OnChanges, Output, SimpleChanges} from '@angular/core';
import {NgFor, NgIf, NgTemplateOutlet} from '@angular/common';
import {FormsModule} from '@angular/forms';
import {TranslatePipe} from '@ngx-translate/core';
import {MatIcon} from '@angular/material/icon';
import {MatIconButton} from '@angular/material/button';
import {MatTooltip} from '@angular/material/tooltip';
import {AdhocFolderModel} from '../../models';
import {
  AdhocFolderDropTarget,
  AdhocFolderDropZone,
  adhocFolderDropZone,
  adhocFolderPath,
  adhocNewFolderParentId,
  isAdhocFolderDescendant,
  readCollapsedAdhocFolderIds,
  resolveAdhocFolderDrop,
  writeCollapsedAdhocFolderIds,
} from './adhoc-folder-tree.util';

export type AdhocFolderSelection = {folderId: number | null; noFolder: boolean};

/** Drag payload MIME types; custom types are readable in `dragover` (only the data is hidden until drop). */
export const ADHOC_FOLDER_DRAG_TYPE = 'application/x-adhoc-folder';
export const ADHOC_TASKS_DRAG_TYPE = 'application/x-adhoc-tasks';

export const ADHOC_FOLDER_NAME_REQUIRED = 'The folder must have a name.';

interface AdhocFolderRow {
  folder: AdhocFolderModel;
  hasChildren: boolean;
}

/** Which row a drag hovers: 'all', 'none' or a folder id, with the zone for the drop line. */
interface AdhocDropHover {
  key: 'all' | 'none' | number;
  zone: AdhocFolderDropZone;
}

/**
 * The Adhoc folder pane (spec §12, §18 Web 7, W8–W13): "Alle opgaver", the folders up to three levels with their
 * open counts, "Uden mappe"; fold/unfold remembered in localStorage; create, inline rename, delete and native
 * drag-and-drop of folders and task rows for managers. Presentational: every change leaves as an event and the
 * container calls the server. Styled by the workspace Archive tree classes plus `_adhoc.scss`.
 */
@Component({
  selector: 'app-adhoc-folder-tree',
  imports: [NgIf, NgFor, NgTemplateOutlet, FormsModule, TranslatePipe, MatIcon, MatIconButton, MatTooltip],
  templateUrl: './adhoc-folder-tree.component.html',
})
export class AdhocFolderTreeComponent implements OnChanges {
  @Input() folders: AdhocFolderModel[] = [];
  @Input() allCount = 0;
  @Input() noFolderCount = 0;
  @Input() selection: AdhocFolderSelection = {folderId: null, noFolder: false};
  @Input() canManage = false;
  /** > 0 while task rows are dragged (the table tells the tree). */
  @Input() taskDragCount = 0;
  @Input() storageKey = 'adhoc-folder-tree-collapsed';

  @Output() selectionChange = new EventEmitter<AdhocFolderSelection>();
  @Output() createFolder = new EventEmitter<{name: string; parentId: number | null}>();
  @Output() renameFolder = new EventEmitter<{id: number; name: string}>();
  @Output() deleteFolder = new EventEmitter<AdhocFolderModel>();
  @Output() moveFolder = new EventEmitter<{id: number; parentId: number | null; beforeId: number | null}>();
  /** "Uden mappe" = null; "Alle opgaver" is not a target for tasks. */
  @Output() tasksDropped = new EventEmitter<{folderId: number | null}>();

  /** Inline `.alert--error` under the tree; cleared on the next action. */
  error: {key: string; params?: Record<string, string>} | null = null;

  rows: AdhocFolderRow[] = [];
  private collapsed = new Set<number>();
  private collapsedLoadedFor: string | null = null;

  creating = false;
  newName = '';

  editingId: number | null = null;
  editName = '';
  /** Escape closes the editor; the blur that follows must not save. */
  private skipNextBlur = false;

  /** The folder whose "Flyt mappe" picker is open (the keyboard path for W10). */
  movingId: number | null = null;
  /** 'all', 'before:<id>' or 'inside:<id>'. */
  moveChoice = 'all';
  moveOptions: {value: string; labelKey: string; params?: Record<string, string>}[] = [];

  dropHover: AdhocDropHover | null = null;
  private draggingFolderId: number | null = null;

  ngOnChanges(changes: SimpleChanges): void {
    if (this.collapsedLoadedFor !== this.storageKey) {
      this.collapsed = new Set(readCollapsedAdhocFolderIds(this.storageKey));
      this.collapsedLoadedFor = this.storageKey;
    }
    if (changes['folders'] && this.folders.length) {
      // Forget folded folders that no longer exist (not before the folders have loaded).
      const ids = new Set(this.folders.map((f) => f.id));
      const kept = [...this.collapsed].filter((id) => ids.has(id));
      if (kept.length !== this.collapsed.size) {
        this.collapsed = new Set(kept);
        this.persistCollapsed();
      }
    }
    if (changes['folders'] || changes['selection']) {
      this.unfoldAncestorsOfSelection();
    }
    this.rebuildRows();
  }

  // -----------------------------------------------------------------
  // Rows and folding
  // -----------------------------------------------------------------

  private childCount(id: number): number {
    return this.folders.filter((f) => f.parentId === id).length;
  }

  private rebuildRows(): void {
    const ids = new Set(this.folders.map((f) => f.id));
    const hidden = new Set<number>();
    this.rows = [];
    for (const folder of this.folders) {
      const parentId = folder.parentId != null && ids.has(folder.parentId) ? folder.parentId : null;
      if (parentId != null && (hidden.has(parentId) || this.collapsed.has(parentId))) {
        hidden.add(folder.id);
        continue;
      }
      this.rows.push({folder, hasChildren: this.childCount(folder.id) > 0});
    }
  }

  private unfoldAncestorsOfSelection(): void {
    const selectedId = this.selection?.folderId;
    if (selectedId == null) {
      return;
    }
    const byId = new Map(this.folders.map((f) => [f.id, f]));
    let changed = false;
    let current = byId.get(selectedId)?.parentId ?? null;
    const seen = new Set<number>();
    while (current != null && !seen.has(current)) {
      seen.add(current);
      if (this.collapsed.delete(current)) {
        changed = true;
      }
      current = byId.get(current)?.parentId ?? null;
    }
    if (changed) {
      this.persistCollapsed();
    }
  }

  isCollapsed(id: number): boolean {
    return this.collapsed.has(id);
  }

  toggle(id: number): void {
    this.error = null;
    if (!this.collapsed.delete(id)) {
      this.collapsed.add(id);
    }
    this.persistCollapsed();
    this.rebuildRows();
  }

  collapseAll(): void {
    this.error = null;
    this.collapsed = new Set(this.folders.filter((f) => this.childCount(f.id) > 0).map((f) => f.id));
    this.persistCollapsed();
    this.rebuildRows();
  }

  expandAll(): void {
    this.error = null;
    this.collapsed.clear();
    this.persistCollapsed();
    this.rebuildRows();
  }

  get hasParents(): boolean {
    return this.folders.some((f) => this.childCount(f.id) > 0);
  }

  private persistCollapsed(): void {
    writeCollapsedAdhocFolderIds(this.storageKey, [...this.collapsed]);
  }

  // -----------------------------------------------------------------
  // Selection
  // -----------------------------------------------------------------

  get allSelected(): boolean {
    return this.selection.folderId == null && !this.selection.noFolder;
  }

  isSelected(folder: AdhocFolderModel): boolean {
    return !this.selection.noFolder && this.selection.folderId === folder.id;
  }

  select(sel: AdhocFolderSelection): void {
    this.error = null;
    this.selectionChange.emit(sel);
  }

  folderIcon(folder: AdhocFolderModel): string {
    if (folder.depth >= 3) {
      return 'subdirectory_arrow_right';
    }
    return this.isSelected(folder) ? 'folder_open' : 'folder';
  }

  // -----------------------------------------------------------------
  // Create (W9)
  // -----------------------------------------------------------------

  /** The parent a new folder gets: the selected folder, or its parent when that is on level 3. */
  get newFolderParentId(): number | null {
    return this.selection.noFolder ? null : adhocNewFolderParentId(this.folders, this.selection.folderId);
  }

  get newFolderParentPath(): string {
    return adhocFolderPath(this.folders, this.newFolderParentId);
  }

  startCreate(): void {
    this.error = null;
    this.creating = true;
    this.newName = '';
    this.focusSoon('adhocNewFolderInput');
  }

  cancelCreate(): void {
    this.creating = false;
    this.newName = '';
  }

  submitCreate(): void {
    const name = this.newName.trim();
    if (!name) {
      this.error = {key: ADHOC_FOLDER_NAME_REQUIRED};
      return;
    }
    this.error = null;
    this.createFolder.emit({name, parentId: this.newFolderParentId});
    this.cancelCreate();
  }

  // -----------------------------------------------------------------
  // Inline rename
  // -----------------------------------------------------------------

  startRename(folder: AdhocFolderModel): void {
    this.error = null;
    this.editingId = folder.id;
    this.editName = folder.name;
    this.skipNextBlur = false;
    this.focusSoon(`adhocFolderRenameInput-${folder.id}`);
  }

  /** Focuses an input once the next render has created it. */
  private focusSoon(id: string): void {
    setTimeout(() => {
      const el = document.getElementById(id);
      if (el instanceof HTMLInputElement) {
        el.select();
      } else {
        el?.focus();
      }
    });
  }

  onRenameKeydown(event: KeyboardEvent, folder: AdhocFolderModel): void {
    if (event.key === 'Enter') {
      event.preventDefault();
      this.saveRename(folder);
    } else if (event.key === 'Escape') {
      event.preventDefault();
      this.skipNextBlur = true;
      this.editingId = null;
      this.error = null;
    }
  }

  onRenameBlur(folder: AdhocFolderModel): void {
    if (this.skipNextBlur) {
      this.skipNextBlur = false;
      return;
    }
    if (this.editingId === folder.id) {
      this.saveRename(folder);
    }
  }

  saveRename(folder: AdhocFolderModel): void {
    const name = this.editName.trim();
    if (!name) {
      this.error = {key: ADHOC_FOLDER_NAME_REQUIRED};
      return;
    }
    this.error = null;
    this.editingId = null;
    if (name !== folder.name) {
      this.renameFolder.emit({id: folder.id, name});
    }
  }

  // -----------------------------------------------------------------
  // "Flyt mappe": the same moves as drag-and-drop, by keyboard or pointer
  // -----------------------------------------------------------------

  /** Opens the picker: top level, or before/inside any folder that is not the folder itself or below it. */
  startMove(folder: AdhocFolderModel): void {
    this.error = null;
    this.editingId = null;
    this.movingId = folder.id;
    this.moveChoice = 'all';
    const targets = this.folders.filter((f) =>
      f.id !== folder.id && !isAdhocFolderDescendant(this.folders, folder.id, f.id));
    this.moveOptions = [
      {value: 'all', labelKey: 'Top level'},
      ...targets.flatMap((f) => {
        const name = adhocFolderPath(this.folders, f.id);
        return [
          {value: `before:${f.id}`, labelKey: 'Before {{name}}', params: {name}},
          {value: `inside:${f.id}`, labelKey: 'Inside {{name}}', params: {name}},
        ];
      }),
    ];
    this.focusSoon(`adhocFolderMoveSelect-${folder.id}`);
  }

  /** Closes the picker and gives focus back to the row's "Flyt mappe" button. */
  cancelMove(): void {
    const id = this.movingId;
    this.movingId = null;
    if (id != null) {
      this.focusSoon(`adhocFolderMove-${id}`);
    }
  }

  /** Resolves the choice like a drop: a valid move is emitted, a refusal shows the inline error and keeps the picker. */
  confirmMove(folder: AdhocFolderModel): void {
    const [zone, id] = this.moveChoice.split(':');
    const target: AdhocFolderDropTarget = zone === 'all'
      ? {kind: 'all'}
      : {kind: 'folder', id: Number(id), zone: zone as AdhocFolderDropZone};
    const result = resolveAdhocFolderDrop(this.folders, folder.id, target);
    if ('errorKey' in result) {
      this.error = {key: result.errorKey, params: result.params};
      return;
    }
    this.error = null;
    this.cancelMove();
    if ('move' in result) {
      this.moveFolder.emit(result.move);
    }
  }

  onDelete(folder: AdhocFolderModel): void {
    this.error = null;
    this.deleteFolder.emit(folder);
  }

  // -----------------------------------------------------------------
  // Drag and drop (W10–W12)
  // -----------------------------------------------------------------

  onFolderDragStart(event: DragEvent, folder: AdhocFolderModel): void {
    if (!this.canManage || this.editingId === folder.id || !event.dataTransfer) {
      return;
    }
    this.error = null;
    this.draggingFolderId = folder.id;
    event.dataTransfer.setData(ADHOC_FOLDER_DRAG_TYPE, String(folder.id));
    event.dataTransfer.setData('text/plain', folder.name);
    event.dataTransfer.effectAllowed = 'move';
  }

  onDragEnd(): void {
    this.draggingFolderId = null;
    this.dropHover = null;
  }

  private dragKind(event: DragEvent): 'folder' | 'tasks' | null {
    const types = Array.from(event.dataTransfer?.types ?? []);
    if (types.includes(ADHOC_FOLDER_DRAG_TYPE) || this.draggingFolderId != null) {
      return 'folder';
    }
    if (types.includes(ADHOC_TASKS_DRAG_TYPE) || this.taskDragCount > 0) {
      return 'tasks';
    }
    return null;
  }

  private zoneFor(event: DragEvent, row: HTMLElement | null): AdhocFolderDropZone {
    const rect = row?.getBoundingClientRect();
    if (rect && rect.height > 0) {
      return adhocFolderDropZone(event.clientY - rect.top, rect.height);
    }
    return adhocFolderDropZone(event.offsetY, row?.offsetHeight ?? 0);
  }

  private hoverFor(event: DragEvent, key: AdhocDropHover['key'], row: HTMLElement | null): AdhocDropHover | null {
    const kind = this.dragKind(event);
    if (kind === 'folder' && this.canManage) {
      return {key, zone: typeof key === 'number' ? this.zoneFor(event, row) : 'inside'};
    }
    // Tasks go into a folder or "Uden mappe", never onto "Alle opgaver".
    if (kind === 'tasks' && key !== 'all') {
      return {key, zone: 'inside'};
    }
    return null;
  }

  onDragOver(event: DragEvent, key: AdhocDropHover['key'], row: HTMLElement | null = null): void {
    const hover = this.hoverFor(event, key, row);
    if (!hover) {
      return;
    }
    event.preventDefault();
    if (event.dataTransfer) {
      event.dataTransfer.dropEffect = 'move';
    }
    this.dropHover = hover;
  }

  onDragLeave(key: AdhocDropHover['key']): void {
    if (this.dropHover?.key === key) {
      this.dropHover = null;
    }
  }

  isDropHover(key: AdhocDropHover['key'], zone: AdhocFolderDropZone): boolean {
    return this.dropHover?.key === key && this.dropHover.zone === zone;
  }

  onDrop(event: DragEvent, key: AdhocDropHover['key'], row: HTMLElement | null = null): void {
    const hover = this.hoverFor(event, key, row);
    const kind = this.dragKind(event);
    const draggedFolderId = this.draggingFolderId;
    this.onDragEnd();
    if (!hover) {
      return;
    }
    event.preventDefault();

    if (kind === 'tasks') {
      this.error = null;
      this.tasksDropped.emit({folderId: typeof key === 'number' ? key : null});
      return;
    }

    const movedId = Number(event.dataTransfer?.getData(ADHOC_FOLDER_DRAG_TYPE)) || draggedFolderId;
    if (!movedId) {
      return;
    }
    const target: AdhocFolderDropTarget =
      key === 'all' ? {kind: 'all'} : key === 'none' ? {kind: 'none'} : {kind: 'folder', id: key, zone: hover.zone};
    const result = resolveAdhocFolderDrop(this.folders, movedId, target);
    if ('move' in result) {
      this.error = null;
      this.moveFolder.emit(result.move);
    } else if ('errorKey' in result) {
      this.error = {key: result.errorKey, params: result.params};
    }
  }

  trackByRow(_: number, row: AdhocFolderRow): number {
    return row.folder.id;
  }
}
