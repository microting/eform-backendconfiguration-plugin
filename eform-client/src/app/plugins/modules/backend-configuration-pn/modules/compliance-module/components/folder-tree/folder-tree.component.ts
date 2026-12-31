import {Component, EventEmitter, Input, OnChanges, Output} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIconButton} from '@angular/material/button';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslatePipe} from '@ngx-translate/core';
import {ComplianceFolderModel} from '../../models/compliance-templates.models';

/** "Uden mappe" as a selection of the tree: no folder id is 0. */
export const WITHOUT_FOLDER = 0;

/** The deepest folder level (0 at the top): three levels, as the server allows (ComplianceFolderService.MaxDepth). */
export const MAX_FOLDER_DEPTH = 2;

export interface ComplianceFolderRow {
  folder: ComplianceFolderModel;
  depth: number;
}

/** The tree as rows in display order, with their depth (0 at the top); `collapsed` folders hide their children. */
export function flattenFolders(folders: ComplianceFolderModel[], collapsed: ReadonlySet<number> = new Set(),
                               depth = 0): ComplianceFolderRow[] {
  return folders.flatMap(folder => [
    {folder, depth},
    ...(collapsed.has(folder.id) ? [] : flattenFolders(folder.children ?? [], collapsed, depth + 1)),
  ]);
}

/** The folders by id, for `folderPathOf`. */
export function foldersById(folders: ComplianceFolderModel[]): Map<number, ComplianceFolderModel> {
  return new Map(flattenFolders(folders).map(r => [r.folder.id, r.folder]));
}

/** A folder's whole path ("Miljøtilsyn › Kontrolplan"), top folder first; empty when the folder is unknown. */
export function folderPathOf(byId: ReadonlyMap<number, ComplianceFolderModel>, folderId: number | null | undefined): string {
  const parts: string[] = [];
  for (let folder = byId.get(folderId ?? -1); folder && parts.length < 10;
       folder = folder.parentId === null ? undefined : byId.get(folder.parentId)) {
    parts.unshift(folder.name);
  }
  return parts.join(' › ');
}

/** The folder and every folder below it. */
export function folderAndBelow(folder: ComplianceFolderModel): ComplianceFolderModel[] {
  return [folder, ...flattenFolders(folder.children ?? []).map(r => r.folder)];
}

/** Drag payloads; custom types are visible in `dragover` (only their data waits for the drop). */
export const COMPLIANCE_FOLDER_DRAG_TYPE = 'application/x-compliance-folder';
export const COMPLIANCE_TEMPLATES_DRAG_TYPE = 'application/x-compliance-templates';

/** A drop target of the tree: "Alle skabeloner" (folders to the top), "Uden mappe" (templates out) or a folder. */
export type ComplianceFolderDropTarget = 'all' | 'none' | number;

/** How many levels of subfolders lie below the folder: 0 without any. */
export function folderHeight(folder: ComplianceFolderModel): number {
  return Math.max(0, ...(folder.children ?? []).map(c => folderHeight(c) + 1));
}

/**
 * Whether a folder may be dropped on the target, as ComplianceFolderService.UpdateAsync allows: never a locked folder,
 * never onto a locked folder, itself or a folder below it, and never deeper than the third level.
 */
export function canMoveFolder(folders: ComplianceFolderModel[], movedId: number,
                              target: ComplianceFolderDropTarget): boolean {
  const rows = flattenFolders(folders);
  const moved = rows.find(r => r.folder.id === movedId)?.folder;
  if (!moved || moved.isLocked || target === 'none') {
    return false;
  }
  if (target === 'all') {
    return moved.parentId != null;
  }
  const into = rows.find(r => r.folder.id === target);
  if (!into || into.folder.isLocked || into.folder.id === moved.parentId
      || folderAndBelow(moved).some(f => f.id === target)) {
    return false;
  }
  return into.depth + 1 + folderHeight(moved) <= MAX_FOLDER_DEPTH;
}

/** Whether checklists may be dropped on the target: "Uden mappe" or a tenant folder. */
export function canDropTemplates(folders: ComplianceFolderModel[], target: ComplianceFolderDropTarget): boolean {
  return target === 'none' || flattenFolders(folders).some(r => r.folder.id === target && !r.folder.isLocked);
}

/** The template ids of a checklist drag ("21,22"); empty for anything else. */
export function parseTemplateIds(data: string | undefined | null): number[] {
  return (data ?? '').split(',').map(Number).filter(id => Number.isInteger(id) && id > 0);
}

/** A folder's name indented by its depth in a <select> (no-break spaces, which an option keeps). */
export function folderIndent(row: ComplianceFolderRow): string {
  return '\u00a0\u00a0'.repeat(row.depth);
}

/**
 * "Mapper": "Alle skabeloner" with the total, "Uden mappe" with its count, the folder tree with template counts
 * (locked Microting folders carry a lock), "Slet" on an empty tenant folder (with its empty subfolders, after a
 * confirmation), and "+ Ny mappe" (inside the selected folder unless it is locked; beside it on the third level).
 * Above it "Fold alle ud" / "Fold alle sammen" and the drag hint: a tenant folder is dragged into another folder or
 * onto "Alle skabeloner" (top level); checklist rows dragged from the list drop on a tenant folder or "Uden mappe".
 * Presentational: the page calls the server. Styled by the workspace Archive and Adhoc tree classes.
 */
@Component({
  selector: 'app-compliance-folder-tree',
  imports: [FormsModule, MatIcon, MatIconButton, MatTooltip, TranslatePipe],
  templateUrl: './folder-tree.component.html',
})
export class ComplianceFolderTreeComponent implements OnChanges {
  @Input() folders: ComplianceFolderModel[] = [];
  @Input() allCount = 0;
  /** Templates without a live folder ("Uden mappe"). */
  @Input() withoutFolderCount = 0;
  /** Null is "Alle skabeloner", WITHOUT_FOLDER is "Uden mappe". */
  @Input() selectedFolderId: number | null = null;

  @Output() selectedFolderIdChange = new EventEmitter<number | null>();
  @Output() createFolder = new EventEmitter<{name: string; parentId: number | null}>();
  /** A confirmed "Slet" of an empty folder and its (empty) subfolders. */
  @Output() deleteFolder = new EventEmitter<number>();
  /** A tenant folder dropped into another folder, or onto "Alle skabeloner" (parentId null). */
  @Output() moveFolder = new EventEmitter<{id: number; parentId: number | null}>();
  /** Checklist rows dropped on a folder, or on "Uden mappe" (folderId null). */
  @Output() dropTemplates = new EventEmitter<{templateIds: number[]; folderId: number | null}>();

  readonly withoutFolder = WITHOUT_FOLDER;

  rows: ComplianceFolderRow[] = [];
  private collapsed = new Set<number>();

  creating = false;
  newName = '';
  /** The folder whose "Slet" waits for confirmation. */
  deleting: ComplianceFolderModel | null = null;
  /** The row a valid drag hovers (outlined). */
  dropTarget: ComplianceFolderDropTarget | null = null;
  private draggingFolderId: number | null = null;

  ngOnChanges(): void {
    this.rebuild();
  }

  private rebuild(): void {
    this.rows = flattenFolders(this.folders, this.collapsed);
  }

  hasChildren(folder: ComplianceFolderModel): boolean {
    return (folder.children ?? []).length > 0;
  }

  isCollapsed(folder: ComplianceFolderModel): boolean {
    return this.collapsed.has(folder.id);
  }

  toggle(folder: ComplianceFolderModel): void {
    if (!this.collapsed.delete(folder.id)) {
      this.collapsed.add(folder.id);
    }
    this.rebuild();
  }

  /** "Fold alle ud": every folder open. */
  expandAll(): void {
    this.collapsed.clear();
    this.rebuild();
  }

  /** "Fold alle sammen": every folder with subfolders closed. */
  collapseAll(): void {
    this.collapsed = new Set(flattenFolders(this.folders).filter(r => this.hasChildren(r.folder)).map(r => r.folder.id));
    this.rebuild();
  }

  // ------------------------------------------------------------------ drag and drop

  onFolderDragStart(event: DragEvent, folder: ComplianceFolderModel): void {
    if (folder.isLocked) {
      return;
    }
    this.draggingFolderId = folder.id;
    if (!event.dataTransfer) {
      return;
    }
    event.dataTransfer.setData(COMPLIANCE_FOLDER_DRAG_TYPE, String(folder.id));
    event.dataTransfer.effectAllowed = 'move';
  }

  onDragEnd(): void {
    this.draggingFolderId = null;
    this.dropTarget = null;
  }

  /** Whether the drag (a folder of this tree, or checklist rows of the list) may drop on the target. */
  private accepts(event: DragEvent, target: ComplianceFolderDropTarget): boolean {
    if (this.draggingFolderId != null) {
      return canMoveFolder(this.folders, this.draggingFolderId, target);
    }
    return Array.from(event.dataTransfer?.types ?? []).includes(COMPLIANCE_TEMPLATES_DRAG_TYPE)
      && canDropTemplates(this.folders, target);
  }

  onDragOver(event: DragEvent, target: ComplianceFolderDropTarget): void {
    if (!this.accepts(event, target)) {
      return;
    }
    event.preventDefault();
    if (event.dataTransfer) {
      event.dataTransfer.dropEffect = 'move';
    }
    this.dropTarget = target;
  }

  onDragLeave(target: ComplianceFolderDropTarget): void {
    if (this.dropTarget === target) {
      this.dropTarget = null;
    }
  }

  onDrop(event: DragEvent, target: ComplianceFolderDropTarget): void {
    const accepted = this.accepts(event, target);
    const folderId = this.draggingFolderId;
    this.onDragEnd();
    if (!accepted) {
      return;
    }
    event.preventDefault();
    const intoFolder = typeof target === 'number' ? target : null;
    if (folderId != null) {
      this.moveFolder.emit({id: folderId, parentId: intoFolder});
      return;
    }
    const templateIds = parseTemplateIds(event.dataTransfer?.getData(COMPLIANCE_TEMPLATES_DRAG_TYPE));
    if (templateIds.length) {
      this.dropTemplates.emit({templateIds, folderId: intoFolder});
    }
  }

  select(folderId: number | null): void {
    this.selectedFolderIdChange.emit(folderId);
  }

  /**
   * A tenant's folder goes into the selected folder, or beside it when that is on the third level, or to the top when
   * that is a locked Microting folder.
   */
  get newFolderParentId(): number | null {
    const selected = flattenFolders(this.folders).find(r => r.folder.id === this.selectedFolderId);
    if (!selected || selected.folder.isLocked) {
      return null;
    }
    return selected.depth < MAX_FOLDER_DEPTH ? selected.folder.id : selected.folder.parentId;
  }

  /** Only an empty tenant folder, with nothing locked below it, can be deleted. */
  canDelete(folder: ComplianceFolderModel): boolean {
    return folder.templateCount === 0 && !folderAndBelow(folder).some(f => f.isLocked);
  }

  askDelete(folder: ComplianceFolderModel): void {
    this.deleting = folder;
  }

  confirmDelete(): void {
    if (this.deleting) {
      this.deleteFolder.emit(this.deleting.id);
    }
    this.deleting = null;
  }

  startCreate(): void {
    this.creating = true;
    this.newName = '';
  }

  cancelCreate(): void {
    this.creating = false;
    this.newName = '';
  }

  submitCreate(): void {
    const name = this.newName.trim();
    if (!name) {
      return;
    }
    this.createFolder.emit({name, parentId: this.newFolderParentId});
    this.cancelCreate();
  }
}
