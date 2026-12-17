import {Component, EventEmitter, Input, OnChanges, Output} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {ComplianceFolderModel} from '../../models/compliance-templates.models';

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

/**
 * "Mapper": "Alle skabeloner" with the total, the folder tree with template counts (locked Microting folders carry a
 * lock), and "+ Ny mappe" (inside the selected folder unless it is locked). Presentational: the page calls the
 * server. Styled by the workspace Archive tree classes.
 */
@Component({
  selector: 'app-compliance-folder-tree',
  imports: [FormsModule, MatIcon, TranslatePipe],
  templateUrl: './folder-tree.component.html',
})
export class ComplianceFolderTreeComponent implements OnChanges {
  @Input() folders: ComplianceFolderModel[] = [];
  @Input() allCount = 0;
  /** Null is "Alle skabeloner". */
  @Input() selectedFolderId: number | null = null;

  @Output() selectedFolderIdChange = new EventEmitter<number | null>();
  @Output() createFolder = new EventEmitter<{name: string; parentId: number | null}>();

  rows: ComplianceFolderRow[] = [];
  private collapsed = new Set<number>();

  creating = false;
  newName = '';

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

  /** A tenant's folder goes into the selected folder, or to the top when that is a locked Microting folder. */
  get newFolderParentId(): number | null {
    const selected = flattenFolders(this.folders).find(r => r.folder.id === this.selectedFolderId)?.folder;
    return selected && !selected.isLocked ? selected.id : null;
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
