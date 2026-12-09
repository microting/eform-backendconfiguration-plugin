import {Component} from '@angular/core';
import {MatDialogRef, MatDialogTitle, MatDialogContent, MatDialogActions} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';

/**
 * "Slet billede?" confirmation (#1100) - gates BOTH photo-delete flavours in
 * the side panel (existing/server-side photos and queued create-mode
 * previews). A pure confirm, like the panel's inline confirm bar for the task
 * delete (`app-adhoc-confirm-bar`): it only closes with `true`/`false` and the
 * panel performs the removal - an existing photo is deleted at once
 * (`DELETE {id}/photos/{photoId}`), a queued one is a local array splice.
 */
@Component({
  selector: 'app-adhoc-photo-delete-modal',
  imports: [TranslatePipe, MatDialogTitle, MatDialogContent, MatDialogActions],
  templateUrl: './adhoc-photo-delete-modal.component.html',
  styleUrls: ['./adhoc-photo-delete-modal.component.scss'],
})
export class AdhocPhotoDeleteModalComponent {
  constructor(public dialogRef: MatDialogRef<AdhocPhotoDeleteModalComponent, boolean>) {
  }

  hide(): void {
    this.dialogRef.close(false);
  }

  confirm(): void {
    this.dialogRef.close(true);
  }
}
