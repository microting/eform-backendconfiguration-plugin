import {Component, OnInit, inject} from '@angular/core';
import {MatCheckbox} from '@angular/material/checkbox';
import {
  MAT_DIALOG_DATA,
  MatDialog,
  MatDialogActions,
  MatDialogContent,
  MatDialogRef,
  MatDialogTitle,
} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, filter, map} from 'rxjs';
import {LogbookPlacementModel} from '../../models/compliance-logbooks.models';
import {complianceErrorText, requireAnswer, requireSuccess} from '../../services/compliance-errors';
import {ComplianceLogbooksService} from '../../services/compliance-logbooks.service';

export const PLACEMENTS_TITLE_KEY = 'Compliance logbook: Place "{{name}}" on properties';
export const PLACEMENT_ENTRIES_KEY = 'Compliance logbook: {{count}} registrations';
export const PLACEMENT_REMOVED_KEY =
  'Compliance logbook: The logbook is removed from the app on the property. The {{count}} registrations stay in Status.';

export interface LogbookPlacementsDialogData {
  templateId: number;
  name: string;
}

/**
 * Program › a logbook: the live properties with a tick where the logbook is placed, the entry count per property,
 * "Læg på alle ejendomme" (ticks every property; nothing is sent until Gem) and Gem, which sends the ticked
 * properties in one PUT. Unticking a property with entries says they stay in Status. Closes with true once saved.
 */
@Component({
  selector: 'app-compliance-logbook-placements-dialog',
  imports: [MatDialogTitle, MatDialogContent, MatDialogActions, MatCheckbox, TranslatePipe],
  templateUrl: './logbook-placements-dialog.component.html',
})
export class ComplianceLogbookPlacementsDialogComponent implements OnInit {
  private dialogRef = inject<MatDialogRef<ComplianceLogbookPlacementsDialogComponent, boolean>>(MatDialogRef);
  private service = inject(ComplianceLogbooksService);
  readonly data = inject<LogbookPlacementsDialogData>(MAT_DIALOG_DATA);
  readonly titleKey = PLACEMENTS_TITLE_KEY;
  readonly entriesKey = PLACEMENT_ENTRIES_KEY;
  readonly warningKey = PLACEMENT_REMOVED_KEY;

  properties: LogbookPlacementModel[] = [];
  ticked = new Set<number>();
  loaded = false;
  saving = false;
  error: string | null = null;

  ngOnInit(): void {
    this.service.getPlacements(this.data.templateId).pipe(requireAnswer(), requireSuccess()).subscribe({
      next: result => {
        this.properties = result.model ?? [];
        this.ticked = new Set(this.properties.filter(p => p.placed).map(p => p.propertyId));
        this.loaded = true;
      },
      error: e => this.error = complianceErrorText(e),
    });
  }

  get allTicked(): boolean {
    return this.properties.length > 0 && this.properties.every(p => this.ticked.has(p.propertyId));
  }

  toggle(property: LogbookPlacementModel, checked: boolean): void {
    if (checked) {
      this.ticked.add(property.propertyId);
    } else {
      this.ticked.delete(property.propertyId);
    }
  }

  /** "Læg på alle ejendomme": every property ticked; Gem still sends it. */
  placeAll(): void {
    this.properties.forEach(p => this.ticked.add(p.propertyId));
  }

  /** A placed property with entries that is unticked: its entries stay in Status, the app no longer lists it there. */
  removesEntries(property: LogbookPlacementModel): boolean {
    return property.placed && property.entryCount > 0 && !this.ticked.has(property.propertyId);
  }

  save(): void {
    if (!this.loaded || this.saving) {
      return;
    }
    this.saving = true;
    this.error = null;
    const propertyIds = this.properties.map(p => p.propertyId).filter(id => this.ticked.has(id));
    this.service.updatePlacements(this.data.templateId, propertyIds).pipe(requireAnswer(), requireSuccess()).subscribe({
      next: () => this.dialogRef.close(true),
      error: e => {
        this.saving = false;
        this.error = complianceErrorText(e);
      },
    });
  }

  cancel(): void {
    this.dialogRef.close();
  }
}

/** Opens the placements dialog; emits once, only when the placements were saved. */
export function openLogbookPlacementsDialog(dialog: MatDialog, data: LogbookPlacementsDialogData): Observable<true> {
  return dialog.open<ComplianceLogbookPlacementsDialogComponent, LogbookPlacementsDialogData, boolean>(
    ComplianceLogbookPlacementsDialogComponent, {data, minWidth: 420, maxWidth: 640})
    .afterClosed().pipe(filter(saved => saved === true), map(() => true as const));
}
