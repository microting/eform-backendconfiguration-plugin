import {Component, inject} from '@angular/core';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {SharedAreasSwitchPreviewModel} from '../../../models/compliance-shared-areas-switch.models';

export interface SharedAreasSwitchDialogData {
  /** True asks "Slå fælles områder til?", false "Slå fælles områder fra?". */
  enabled: boolean;
  /** Turning on: what it would do per property. */
  properties: SharedAreasSwitchPreviewModel[];
}

/**
 * Asks before the switch is flipped. On: the preview per property ("<ejendom>: 3 områder knyttes til eksisterende, 2
 * oprettes"), "Annullér" / "Slå til". Off: "Områder og opgaver bliver, som de er.", "Annullér" / "Slå fra". Closes
 * with true on the confirm button, false otherwise.
 */
@Component({
  selector: 'app-compliance-shared-areas-switch-dialog',
  imports: [MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './shared-areas-switch-dialog.component.html',
})
export class ComplianceSharedAreasSwitchDialogComponent {
  private dialogRef = inject<MatDialogRef<ComplianceSharedAreasSwitchDialogComponent, boolean>>(MatDialogRef);
  readonly data = inject<SharedAreasSwitchDialogData>(MAT_DIALOG_DATA);

  close(confirmed: boolean): void {
    this.dialogRef.close(confirmed);
  }
}
