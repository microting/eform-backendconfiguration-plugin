import {Component, inject} from '@angular/core';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {
  ROLE_RIGHTS_GAIN_TEXT,
  RoleRightsPreviewWorker,
  roleStandardFunctionLabel,
} from '../../models/compliance-role-rights.models';
import {workerFullName} from '../../models/compliance-workers.models';

/** "on": the preview ("who gains what") before the switch is turned on; "off": a plain confirmation. */
export interface RoleRightsDialogData {
  mode: 'on' | 'off';
  workers: RoleRightsPreviewWorker[];
  /** R17b: how many workers keep a right their role standard does not give. */
  keepCount?: number;
}

/** Closes with true on "Slå til" / "Slå fra", with nothing on "Annullér". */
@Component({
  selector: 'app-compliance-role-rights-dialog',
  imports: [MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './role-rights-dialog.component.html',
})
export class ComplianceRoleRightsDialogComponent {
  private dialogRef = inject<MatDialogRef<ComplianceRoleRightsDialogComponent, boolean>>(MatDialogRef);
  readonly data = inject<RoleRightsDialogData>(MAT_DIALOG_DATA);
  readonly fullName = workerFullName;
  readonly gainText = (gain: string) => ROLE_RIGHTS_GAIN_TEXT[gain] ?? gain;
  readonly functionLabel = roleStandardFunctionLabel;

  confirm(): void {
    this.dialogRef.close(true);
  }

  cancel(): void {
    this.dialogRef.close();
  }
}
