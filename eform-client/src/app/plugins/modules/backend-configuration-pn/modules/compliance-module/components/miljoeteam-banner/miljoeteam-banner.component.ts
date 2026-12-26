import {Component, EventEmitter, Input, Output, inject} from '@angular/core';
import {MatDialog} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {MiljoeteamProperty, MiljoeteamStatusModel, bannerHeading} from '../../models/compliance-worker-groups.models';
import {
  ComplianceMiljoeteamAssignDialogComponent,
  MiljoeteamAssignDialogData,
} from './assign-dialog/assign-dialog.component';

/**
 * The Miljøteam rule (R11): "‹n› ejendomme mangler en medarbejder fra Miljøteam" with one "Tildel" per property, or,
 * when every property is covered, the green "Reglen er overholdt" line. Shows nothing until Miljøteam exists. Emits
 * `assigned` with the success text once a "Tildel" dialog has saved, so the host page reloads.
 */
@Component({
  selector: 'app-compliance-miljoeteam-banner',
  imports: [TranslatePipe],
  templateUrl: './miljoeteam-banner.component.html',
})
export class ComplianceMiljoeteamBannerComponent {
  private dialog = inject(MatDialog);

  @Input() status: MiljoeteamStatusModel | null = null;
  @Output() assigned = new EventEmitter<string>();

  get heading() {
    return this.status ? bannerHeading(this.status) : null;
  }

  assign(property: MiljoeteamProperty): void {
    const status = this.status;
    if (!status?.tagId) {
      return;
    }
    const data: MiljoeteamAssignDialogData = {property, tagId: status.tagId};
    this.dialog.open<ComplianceMiljoeteamAssignDialogComponent, MiljoeteamAssignDialogData, string>(
      ComplianceMiljoeteamAssignDialogComponent, {data, minWidth: 520, maxWidth: '95vw'})
      .afterClosed().subscribe(text => {
        if (text) {
          this.assigned.emit(text);
        }
      });
  }
}
