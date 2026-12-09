import {Component, Inject} from '@angular/core';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';

export interface AdhocRuleEnableModalData {
  /** Adhoc app installs seen in the last 30 days on a version that does not know the rule. */
  oldClientInstalls30d: number;
}

/**
 * R-2 (spec §7.5): before the submit-only rule is switched on while old app versions are still in use, the leader
 * is told what those versions will do. Closes with true on "Slå til".
 */
@Component({
  selector: 'app-adhoc-rule-enable-modal',
  imports: [TranslatePipe, MatDialogTitle, MatDialogContent, MatDialogActions],
  templateUrl: './adhoc-rule-enable-modal.component.html',
})
export class AdhocRuleEnableModalComponent {
  constructor(
    public dialogRef: MatDialogRef<AdhocRuleEnableModalComponent, boolean>,
    @Inject(MAT_DIALOG_DATA) public data: AdhocRuleEnableModalData,
  ) {
  }

  cancel(): void {
    this.dialogRef.close(false);
  }

  confirm(): void {
    this.dialogRef.close(true);
  }
}
