import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {finalize} from 'rxjs';
import {MiljoeteamProperty, miljoeteamCandidates} from '../../../models/compliance-worker-groups.models';
import {WorkerListRow, workerFullName} from '../../../models/compliance-workers.models';
import {complianceErrorText, requireSuccess} from '../../../services/compliance-errors';
import {ComplianceWorkerGroupsService} from '../../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';

export interface MiljoeteamAssignDialogData {
  property: MiljoeteamProperty;
  tagId: number;
}

/**
 * "Tildel Miljøteam på ‹ejendom›": the active workers with access to the property, and below them all others (who
 * get access to the property when chosen), searchable by name. Closes with the success text
 * ("‹navne› er nu i Miljøteam på ‹ejendom›.") once the server has saved; a refusal keeps it open with the reason.
 */
@Component({
  selector: 'app-compliance-miljoeteam-assign-dialog',
  imports: [FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './assign-dialog.component.html',
})
export class ComplianceMiljoeteamAssignDialogComponent implements OnInit {
  private dialogRef = inject<MatDialogRef<ComplianceMiljoeteamAssignDialogComponent, string>>(MatDialogRef);
  private service = inject(ComplianceWorkerGroupsService);
  private workersService = inject(ComplianceWorkersService);
  private translate = inject(TranslateService);
  readonly data = inject<MiljoeteamAssignDialogData>(MAT_DIALOG_DATA);

  readonly fullName = workerFullName;
  withAccess: WorkerListRow[] = [];
  others: WorkerListRow[] = [];
  chosen = new Set<number>();
  search = '';
  loaded = false;
  saving = false;
  /** "Vælg mindst én medarbejder." after a Tildel without a choice. */
  noneChosen = false;
  error: string | null = null;

  ngOnInit(): void {
    this.workersService.list({tab: 'active'}).pipe(requireSuccess()).subscribe({
      next: result => {
        const split = miljoeteamCandidates(result.model?.rows ?? [], this.data.tagId, this.data.property.id);
        this.withAccess = split.withAccess;
        this.others = split.others;
        this.loaded = true;
      },
      error: e => {
        this.error = complianceErrorText(e);
        this.loaded = true;
      },
    });
  }

  get filteredOthers(): WorkerListRow[] {
    const search = this.search.trim().toLocaleLowerCase();
    return search ? this.others.filter(w => workerFullName(w).toLocaleLowerCase().includes(search)) : this.others;
  }

  toggle(siteId: number, on: boolean): void {
    if (on) {
      this.chosen.add(siteId);
      this.noneChosen = false;
    } else {
      this.chosen.delete(siteId);
    }
  }

  assign(): void {
    if (this.saving) {
      return;
    }
    if (this.chosen.size === 0) {
      this.noneChosen = true;
      return;
    }
    this.saving = true;
    this.error = null;
    this.service.assignMiljoeteam(this.data.property.id, [...this.chosen])
      .pipe(requireSuccess(), finalize(() => (this.saving = false)))
      .subscribe({
        next: result => this.dialogRef.close(this.translate.instant(
          'Compliance groups: {{names}} are now in Miljøteam on {{property}}.',
          {names: (result.model?.names ?? []).join(', '), property: this.data.property.name})),
        error: e => (this.error = complianceErrorText(e)),
      });
  }

  cancel(): void {
    this.dialogRef.close('');
  }
}
