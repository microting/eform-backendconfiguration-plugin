import {Component, OnInit, inject} from '@angular/core';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {ComplianceTemplateUsageModel} from '../../models/compliance-templates.models';
import {complianceErrorText} from '../../services/compliance-errors';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';

export interface TemplateUsageDialogData {
  templateId: number;
  name: string;
}

/** "Bruges på N ejendomme": the properties the template is used on, by name, each marked when it has own points. */
@Component({
  selector: 'app-compliance-template-usage-dialog',
  imports: [MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './template-usage-dialog.component.html',
})
export class ComplianceTemplateUsageDialogComponent implements OnInit {
  private dialogRef = inject<MatDialogRef<ComplianceTemplateUsageDialogComponent>>(MatDialogRef);
  private service = inject(ComplianceTemplatesService);
  readonly data = inject<TemplateUsageDialogData>(MAT_DIALOG_DATA);

  properties: ComplianceTemplateUsageModel[] = [];
  loaded = false;
  error: string | null = null;

  ngOnInit(): void {
    this.service.getUsage(this.data.templateId).subscribe({
      next: result => {
        this.loaded = true;
        if (result?.success) {
          this.properties = result.model ?? [];
        } else {
          this.error = complianceErrorText(result);
        }
      },
      error: error => {
        this.loaded = true;
        this.error = complianceErrorText(error);
      },
    });
  }

  close(): void {
    this.dialogRef.close();
  }
}
