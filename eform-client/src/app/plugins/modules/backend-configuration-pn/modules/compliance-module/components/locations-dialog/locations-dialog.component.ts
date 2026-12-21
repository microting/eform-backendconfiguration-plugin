import {Component, ViewChild, inject} from '@angular/core';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {PropertyLocationModel} from '../../models/compliance-locations.models';
import {ComplianceLocationsTreeComponent, LocationRow} from '../locations-tree/locations-tree.component';

// Until Task 6 removes the dialog and points every importer at the tree file.
export {
  LOCATION_KIND_LABELS,
  LocationRow,
  ModuleBox,
  flattenLocations,
  moduleBoxes,
} from '../locations-tree/locations-tree.component';

export interface LocationsDialogData {
  propertyId: number;
}

/** "Områder" in a dialog: the area tree of the property. Closes with true when anything changed, so the tab reloads. */
@Component({
  selector: 'app-compliance-locations-dialog',
  imports: [ComplianceLocationsTreeComponent, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './locations-dialog.component.html',
})
export class ComplianceLocationsDialogComponent {
  private dialogRef = inject<MatDialogRef<ComplianceLocationsDialogComponent, boolean>>(MatDialogRef);
  readonly data = inject<LocationsDialogData>(MAT_DIALOG_DATA);

  @ViewChild(ComplianceLocationsTreeComponent, {static: true}) private tree!: ComplianceLocationsTreeComponent;

  changed = false;

  // The tree's state, for the dialog specs until Task 6 moves them to the tree component.
  get rows(): LocationRow[] {
    return this.tree.rows;
  }

  get closing(): PropertyLocationModel | null {
    return this.tree.closing;
  }

  askDelete(row: LocationRow): void {
    this.tree.askDelete(row);
  }

  close(): void {
    this.dialogRef.close(this.changed);
  }
}
