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

/** The folder and every folder below it. */
export function folderAndBelow(folder: ComplianceFolderModel): ComplianceFolderModel[] {
  return [folder, ...flattenFolders(folder.children ?? []).map(r => r.folder)];
}

/** A folder's name indented by its depth in a <select> (no-break spaces, which an option keeps). */
export function folderIndent(row: ComplianceFolderRow): string {
  return '\u00a0\u00a0'.repeat(row.depth);
}

/**
 * "Mapper": "Alle skabeloner" with the total, "Uden mappe" with its count, the folder tree with template counts
 * (locked Microting folders carry a lock), "Slet" on an empty tenant folder (with its empty subfolders, after a
 * confirmation), and "+ Ny mappe" (inside the selected folder unless it is locked; beside it on the third level).
 * Presentational: the page calls the server. Styled by the workspace Archive tree classes.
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

  readonly withoutFolder = WITHOUT_FOLDER;

  rows: ComplianceFolderRow[] = [];
  private collapsed = new Set<number>();

  creating = false;
  newName = '';
  /** The folder whose "Slet" waits for confirmation. */
  deleting: ComplianceFolderModel | null = null;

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
