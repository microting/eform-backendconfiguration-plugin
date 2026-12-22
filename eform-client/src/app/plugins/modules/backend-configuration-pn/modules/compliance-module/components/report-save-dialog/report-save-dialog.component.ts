import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {finalize} from 'rxjs';
import {ArchiveFolderOption, folderOptions} from '../../../../helpers';
import {BackendConfigurationPnArchiveFoldersService} from '../../../../services';
import {ArchiveFolderPickerComponent} from '../../../files/components/archive-folder-picker/archive-folder-picker.component';
import {ControlReportSpecModel, SavedControlReportModel} from '../../models/compliance-reports.models';
import {complianceErrorText, requireAnswer} from '../../services/compliance-errors';
import {ComplianceReportsService} from '../../services/compliance-reports.service';

export interface ReportSaveDialogData {
  spec: ControlReportSpecModel;
  /** År til dato or the current calendar year: "Opdater automatisk hver måned" is offered, and on. */
  mayAutoUpdate: boolean;
}

/** SavedControlReportService.NameMaxLength. */
export const REPORT_NAME_MAX_LENGTH = 250;

/**
 * "Gem i Arkivet": Navn, Mappe i Arkivet (the archive's own picker) and, for a period that still grows, "Opdater
 * automatisk hver måned" (on by default). Gem posts once; the save archives one PDF per property inside the request.
 * The dialog closes with the saved report for "Gemt i Arkivet"; a refusal is shown as it comes and the dialog stays.
 */
@Component({
  selector: 'app-compliance-report-save-dialog',
  imports: [FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe, ArchiveFolderPickerComponent],
  templateUrl: './report-save-dialog.component.html',
})
export class ComplianceReportSaveDialogComponent implements OnInit {
  private dialogRef = inject<MatDialogRef<ComplianceReportSaveDialogComponent, SavedControlReportModel>>(MatDialogRef);
  private service = inject(ComplianceReportsService);
  private foldersService = inject(BackendConfigurationPnArchiveFoldersService);
  readonly data = inject<ReportSaveDialogData>(MAT_DIALOG_DATA);

  readonly nameMaxLength = REPORT_NAME_MAX_LENGTH;

  name = '';
  folderId: number | null = null;
  folderOptions: ArchiveFolderOption[] = [];
  autoUpdate = this.data.mayAutoUpdate;
  saving = false;
  error: string | null = null;

  ngOnInit(): void {
    // `propertyIds` scope only the counts; the tree is the same for every property.
    this.foldersService.getFolders([]).subscribe(res => {
      if (res?.success && res.model) {
        this.folderOptions = folderOptions(res.model);
      }
    });
  }

  get canSave(): boolean {
    return !this.saving && !!this.name.trim() && this.folderId != null;
  }

  save(): void {
    if (!this.canSave) {
      return;
    }
    this.saving = true;
    this.error = null;
    this.service.save({
      ...this.data.spec,
      name: this.name.trim(),
      archiveFolderId: this.folderId!,
      // Starts as data.mayAutoUpdate, and its box exists only then.
      autoUpdate: this.autoUpdate,
    }).pipe(requireAnswer(), finalize(() => (this.saving = false))).subscribe({
      next: result => {
        if (result?.success) {
          this.dialogRef.close(result.model);
        } else {
          this.error = complianceErrorText(result);
        }
      },
      error: e => (this.error = complianceErrorText(e)),
    });
  }

  cancel(): void {
    this.dialogRef.close();
  }
}
