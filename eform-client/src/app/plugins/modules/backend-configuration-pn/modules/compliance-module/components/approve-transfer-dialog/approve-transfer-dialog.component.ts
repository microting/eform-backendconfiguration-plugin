import {Component, inject} from '@angular/core';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable} from 'rxjs';
import {complianceErrorText, requireAnswer} from '../../services/compliance-errors';

/** One line of the diff: "+ Slagtesvin ×2" or "− Vaskerum". */
export interface ApproveTransferItem {
  label: string;
  change: 'add' | 'remove';
  count: number;
}

/** The diff of one row (a property, an employee). */
export interface ApproveTransferGroup {
  title: string;
  items: ApproveTransferItem[];
}

/** What the apply did: a translated summary, the refused lines and any notes. */
export interface ApproveTransferOutcome {
  summary: {key: string; params?: Record<string, unknown>};
  refused: {title: string; label: string; message: string}[];
  notes: string[];
}

export interface ApproveTransferData {
  /** Translation keys. */
  title: string;
  lead: string;
  groups: ApproveTransferGroup[];
  /** Sends the draft once; errors (a refused request, no answer) show in the dialog. */
  apply: () => Observable<ApproveTransferOutcome>;
}

/** Shown when the apply failed without a reason. */
export const APPROVE_TRANSFER_ERROR = 'Compliance approve transfer: The changes could not be transferred';

/**
 * "Godkend og overfør" (N3, shared with R12): the draft's diff, then the result. It knows nothing about what it
 * transfers. It closes with true once an apply has answered (the caller reads its data again), else with false.
 */
@Component({
  selector: 'app-compliance-approve-transfer-dialog',
  imports: [MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './approve-transfer-dialog.component.html',
})
export class ComplianceApproveTransferDialogComponent {
  private dialogRef = inject<MatDialogRef<ComplianceApproveTransferDialogComponent, boolean>>(MatDialogRef);
  readonly data = inject<ApproveTransferData>(MAT_DIALOG_DATA);

  busy = false;
  error: string | null = null;
  outcome: ApproveTransferOutcome | null = null;

  approve(): void {
    if (this.busy || this.outcome) {
      return;
    }
    this.busy = true;
    this.error = null;
    this.dialogRef.disableClose = true;
    this.data.apply().pipe(requireAnswer()).subscribe({
      next: outcome => {
        this.outcome = outcome;
        this.busy = false;
      },
      error: e => {
        this.error = complianceErrorText(e, APPROVE_TRANSFER_ERROR);
        this.busy = false;
        this.dialogRef.disableClose = false;
      },
    });
  }

  close(): void {
    this.dialogRef.close(this.outcome !== null);
  }
}
