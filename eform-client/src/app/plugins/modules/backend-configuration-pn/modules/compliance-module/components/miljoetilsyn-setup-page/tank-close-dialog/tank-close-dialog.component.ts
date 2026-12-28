import {Component, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {
  MAT_DIALOG_DATA,
  MatDialogActions,
  MatDialogContent,
  MatDialogRef,
  MatDialogTitle,
} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';

export interface TankCloseDialogData {
  name: string;
}

/** The answer of "Nedlæg": the optional reason, or undefined when the admin regrets. */
export interface TankCloseDialogResult {
  reason: string | null;
}

/** At most this many characters, as PropertyTanks.ClosedReason stores. */
export const TANK_CLOSE_REASON_MAX = 500;

/** "Nedlæg <beholder>?" (Skallen nedlaeg.js): closes now, with an optional reason; past dates are not offered. */
@Component({
  selector: 'app-compliance-tank-close-dialog',
  imports: [FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './tank-close-dialog.component.html',
})
export class ComplianceTankCloseDialogComponent {
  readonly data = inject<TankCloseDialogData>(MAT_DIALOG_DATA);
  private dialogRef = inject(MatDialogRef<ComplianceTankCloseDialogComponent, TankCloseDialogResult>);

  readonly maxLength = TANK_CLOSE_REASON_MAX;
  reason = '';

  confirm(): void {
    const reason = this.reason.trim();
    this.dialogRef.close({reason: reason || null});
  }

  cancel(): void {
    this.dialogRef.close();
  }
}
