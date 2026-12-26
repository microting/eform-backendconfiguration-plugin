import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {finalize} from 'rxjs';
import {StandardGroupPreviewRow} from '../../../models/compliance-worker-groups.models';
import {complianceErrorText, requireSuccess} from '../../../services/compliance-errors';
import {ComplianceWorkerGroupsService} from '../../../services/compliance-worker-groups.service';

/**
 * "Opret standardgrupper": the preview of the eight names, each one ticked unless a group by that name exists
 * ("findes allerede", disabled), and a note when Miljøteam will be created too. Add-only: nothing is deleted or
 * renamed. Closes with true once the server has created the ticked names.
 */
@Component({
  selector: 'app-compliance-standard-groups-dialog',
  imports: [FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './standard-groups-dialog.component.html',
})
export class ComplianceStandardGroupsDialogComponent implements OnInit {
  private dialogRef = inject<MatDialogRef<ComplianceStandardGroupsDialogComponent, boolean>>(MatDialogRef);
  private service = inject(ComplianceWorkerGroupsService);

  rows: StandardGroupPreviewRow[] = [];
  miljoeteamMissing = false;
  ticked = new Set<string>();
  loaded = false;
  saving = false;
  error: string | null = null;

  ngOnInit(): void {
    this.service.standardPreview().pipe(requireSuccess()).subscribe({
      next: result => {
        this.rows = result.model?.names ?? [];
        this.miljoeteamMissing = result.model?.miljoeteamMissing ?? false;
        this.ticked = new Set(this.rows.filter(r => !r.exists).map(r => r.name));
        this.loaded = true;
      },
      error: e => {
        this.error = complianceErrorText(e);
        this.loaded = true;
      },
    });
  }

  get canCreate(): boolean {
    return !this.saving && this.ticked.size > 0;
  }

  toggle(name: string, on: boolean): void {
    if (on) {
      this.ticked.add(name);
    } else {
      this.ticked.delete(name);
    }
  }

  create(): void {
    if (!this.canCreate) {
      return;
    }
    this.saving = true;
    this.error = null;
    const names = this.rows.filter(r => this.ticked.has(r.name)).map(r => r.name);
    this.service.createStandard(names).pipe(requireSuccess(), finalize(() => (this.saving = false)))
      .subscribe({
        next: () => this.dialogRef.close(true),
        error: e => (this.error = complianceErrorText(e)),
      });
  }

  cancel(): void {
    this.dialogRef.close(false);
  }
}
