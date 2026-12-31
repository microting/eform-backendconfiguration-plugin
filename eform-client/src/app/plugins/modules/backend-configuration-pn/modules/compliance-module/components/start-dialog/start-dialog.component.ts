import {Component, InjectionToken, inject} from '@angular/core';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {ControlPlanningRowModel} from '../../models/compliance-planning.models';

export interface StartDialogData {
  rows: ControlPlanningRowModel[];
}

/** The clock the module's dialogs and pages read "today" from (a spec pins it). */
export const COMPLIANCE_NOW = new InjectionToken<() => Date>('COMPLIANCE_NOW', {
  providedIn: 'root',
  factory: () => () => new Date(),
});

/** A date as the user's calendar shows it: "yyyy-MM-dd". */
export function localIsoDate(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

/**
 * "Genoptag": says that dates in the pause come back overdue, and closes with true on "Genoptag". Starting is done
 * on the task card itself (start date and group are the card's own), so the dialog has no start mode.
 */
@Component({
  selector: 'app-compliance-start-dialog',
  imports: [MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './start-dialog.component.html',
})
export class ComplianceStartDialogComponent {
  private dialogRef = inject<MatDialogRef<ComplianceStartDialogComponent, true>>(MatDialogRef);
  readonly data = inject<StartDialogData>(MAT_DIALOG_DATA);

  confirm(): void {
    this.dialogRef.close(true);
  }

  cancel(): void {
    this.dialogRef.close();
  }
}
