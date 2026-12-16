import {Component, Inject} from '@angular/core';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';

export interface AdhocFolderDeleteModalData {
  name: string;
  /** The folder and its subfolders (from the dry run). */
  folderCount: number;
  /** Live tasks in the subtree; they move to "Uden mappe". */
  movedTaskCount: number;
}

/**
 * Confirms a folder delete (spec §12, Q6/O-2) with the dry run's counts. Closes with true on confirm; the container
 * then calls the real delete.
 */
@Component({
  selector: 'app-adhoc-folder-delete-modal',
  imports: [TranslatePipe, MatDialogTitle, MatDialogContent, MatDialogActions],
  templateUrl: './adhoc-folder-delete-modal.component.html',
})
export class AdhocFolderDeleteModalComponent {
  constructor(
    public dialogRef: MatDialogRef<AdhocFolderDeleteModalComponent, boolean>,
    @Inject(MAT_DIALOG_DATA) public data: AdhocFolderDeleteModalData,
  ) {
  }

  cancel(): void {
    this.dialogRef.close(false);
  }

  confirm(): void {
    this.dialogRef.close(true);
  }
}
