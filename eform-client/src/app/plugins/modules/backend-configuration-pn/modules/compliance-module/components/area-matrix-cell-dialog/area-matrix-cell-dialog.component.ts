import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {AREA_MATRIX_MAX_CELL_COUNT, AreaMatrixCellArea} from '../../models/compliance-area-matrix.models';
import {ComplianceAreaMatrixService} from '../../services/compliance-area-matrix.service';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';

export interface AreaMatrixCellDialogData {
  service: ComplianceAreaMatrixService;
  propertyId: number;
  typeId: number;
  propertyName: string;
  typeName: string;
  /** The count the matrix read. */
  currentCount: number;
  /** The draft's choice so far. */
  targetCount: number;
  closeLocationIds: number[];
}

/** The draft's new choice for the cell. */
export interface AreaMatrixCellChoice {
  targetCount: number;
  closeLocationIds: number[];
}

export const AREA_MATRIX_CELL_LOAD_ERROR = 'Compliance area matrix: The areas could not be loaded';

/**
 * A cell's areas (N3, E3): "Afslut" per area, or "Nye områder" to add more, never both at once. Opened from the count,
 * and instead of clearing a cell that holds 2 or more. Closes with the choice, or with nothing on "Annuller".
 */
@Component({
  selector: 'app-compliance-area-matrix-cell-dialog',
  imports: [FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './area-matrix-cell-dialog.component.html',
})
export class ComplianceAreaMatrixCellDialogComponent implements OnInit {
  private dialogRef = inject<MatDialogRef<ComplianceAreaMatrixCellDialogComponent, AreaMatrixCellChoice>>(MatDialogRef);
  readonly data = inject<AreaMatrixCellDialogData>(MAT_DIALOG_DATA);

  areas: AreaMatrixCellArea[] = [];
  loaded = false;
  error: string | null = null;
  closing = new Set<number>(this.data.closeLocationIds);
  adding = Math.max(0, this.data.targetCount - this.data.currentCount);

  ngOnInit(): void {
    this.data.service.cell(this.data.propertyId, this.data.typeId).pipe(requireSuccess()).subscribe({
      next: result => {
        this.areas = result.model ?? [];
        // A close the draft chose for an area no longer in the cell is dropped.
        this.closing = new Set([...this.closing].filter(id => this.areas.some(a => a.id === id)));
        this.loaded = true;
      },
      error: e => (this.error = complianceErrorText(e, AREA_MATRIX_CELL_LOAD_ERROR)),
    });
  }

  /** The cell changed on the server since the matrix was read: the page must be read again first. */
  get countChanged(): boolean {
    return this.loaded && this.areas.length !== this.data.currentCount;
  }

  get maxAdding(): number {
    return Math.max(0, AREA_MATRIX_MAX_CELL_COUNT - this.data.currentCount);
  }

  toggleClose(id: number, checked: boolean): void {
    if (checked) {
      this.closing.add(id);
      this.adding = 0;
    } else {
      this.closing.delete(id);
    }
  }

  step(by: number): void {
    if (this.closing.size === 0) {
      this.adding = Math.max(0, Math.min(this.maxAdding, this.adding + by));
    }
  }

  done(): void {
    const closeLocationIds = this.areas.filter(a => this.closing.has(a.id)).map(a => a.id);
    this.dialogRef.close({
      targetCount: this.data.currentCount - closeLocationIds.length + this.adding,
      closeLocationIds,
    });
  }

  cancel(): void {
    this.dialogRef.close();
  }
}
