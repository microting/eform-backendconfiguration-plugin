import {Component, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {finalize} from 'rxjs';
import {
  RESIGN_REASON_OPTIONS,
  RESIGN_REASON_TEXT_MAX_LENGTH,
  WorkerListRow,
  WorkerResignModel,
  WorkerResignReason,
  workerFullName,
} from '../../../models/compliance-workers.models';
import {localDateString} from '../../../models/compliance-rollouts.models';
import {complianceErrorText, requireSuccess} from '../../../services/compliance-errors';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {COMPLIANCE_NOW} from '../../start-dialog/start-dialog.component';

export interface WorkerResignDialogData {
  row: WorkerListRow;
}

/** "Det sker ved ophør", the four lines (the last without "eller slettes derfra": deleting is a later step). */
export const RESIGN_CONSEQUENCES = [
  'Compliance workers: Access to AppM6 is closed after the last working day.',
  'Compliance workers: The worker is removed from work plans, groups and chat from the same day.',
  'Compliance workers: Hours and registrations stay for payroll and documentation.',
  'Compliance workers: The worker is moved to Resigned and can be rehired from there.',
];

/**
 * "Ophør ‹navn›": Sidste arbejdsdag (today by default), Årsag (valgfri) with the five reasons, and a text only for
 * "Andet" (required there, at most 250 characters). Closes with true once the server has resigned the worker; a
 * refusal keeps the dialog open with the server's reason.
 */
@Component({
  selector: 'app-compliance-worker-resign-dialog',
  imports: [FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './resign-dialog.component.html',
})
export class ComplianceWorkerResignDialogComponent {
  private dialogRef = inject<MatDialogRef<ComplianceWorkerResignDialogComponent, boolean>>(MatDialogRef);
  private service = inject(ComplianceWorkersService);
  readonly data = inject<WorkerResignDialogData>(MAT_DIALOG_DATA);

  readonly reasons = RESIGN_REASON_OPTIONS;
  readonly consequences = RESIGN_CONSEQUENCES;
  readonly reasonTextMaxLength = RESIGN_REASON_TEXT_MAX_LENGTH;
  readonly fullName = workerFullName(this.data.row);
  readonly other = WorkerResignReason.Other;

  resignedAt = localDateString(inject(COMPLIANCE_NOW)());
  reason: WorkerResignReason | null = null;
  reasonText = '';
  saving = false;
  error: string | null = null;

  get canResign(): boolean {
    return !this.saving && !!this.resignedAt && (this.reason !== WorkerResignReason.Other || !!this.reasonText.trim());
  }

  get model(): WorkerResignModel {
    return {
      resignedAt: this.resignedAt,
      reason: this.reason,
      reasonText: this.reason === WorkerResignReason.Other ? this.reasonText.trim() : null,
    };
  }

  resign(): void {
    if (!this.canResign) {
      return;
    }
    this.saving = true;
    this.error = null;
    this.service.resign(this.data.row.siteId, this.model)
      .pipe(requireSuccess(), finalize(() => (this.saving = false)))
      .subscribe({
        next: () => this.dialogRef.close(true),
        error: e => (this.error = complianceErrorText(e)),
      });
  }

  cancel(): void {
    this.dialogRef.close(false);
  }

}
