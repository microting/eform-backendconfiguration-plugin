import {Component, EventEmitter, Input, Output, inject} from '@angular/core';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslatePipe} from '@ngx-translate/core';
import {MiljoeteamProperty, MiljoeteamStatusModel, bannerHeading} from '../../models/compliance-worker-groups.models';
import {
  ComplianceMiljoeteamAssignDialogComponent,
  MiljoeteamAssignDialogData,
} from './assign-dialog/assign-dialog.component';

/**
 * The Miljøteam rule (R11, P2): an amber card "‹n› ejendomme mangler en medarbejder fra Miljøteam" with the properties
 * as chips (a chip opens "Tildel" for its property; the card's "Tildel" opens the first), or, when every property is
 * covered, the green "Reglen er overholdt" line. Shows nothing until Miljøteam exists. Emits
 * `assigned` with the success text once a "Tildel" dialog has saved, so the host page reloads.
 */
@Component({
  selector: 'app-compliance-miljoeteam-banner',
  imports: [MatIcon, MatTooltip, TranslatePipe],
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
