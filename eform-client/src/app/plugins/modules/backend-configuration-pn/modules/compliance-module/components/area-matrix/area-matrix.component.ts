import {ChangeDetectionStrategy, Component, EventEmitter, Input, Output} from '@angular/core';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslatePipe} from '@ngx-translate/core';
import {
  AreaMatrixGroup,
  AreaMatrixRowModel,
  AreaMatrixTypeModel,
  groupMatrixColumns,
  matrixAddressLine,
  matrixCount,
} from '../../models/compliance-area-matrix.models';
import {AreaMatrixDraft, draftTarget} from '../../models/compliance-area-matrix-draft';

/** A cell the editable matrix asks about. */
export interface AreaMatrixCellEvent {
  row: AreaMatrixRowModel;
  type: AreaMatrixTypeModel;
}

/**
 * The Opsætning matrix (R5): properties × area types, grouped Stalde, Rum and Udendørs, a count per cell (0 shows
 * empty) and "+n uden type" at the end of each row. Presentational: the page loads the data. Read only by default;
 * `editable` (N3) gives each cell a checkbox and its count as a button, the type names set their column and each row
 * a "Kopiér række", all as events for the page's draft.
 */
@Component({
  selector: 'app-compliance-area-matrix',
  imports: [MatIcon, MatTooltip, TranslatePipe],
  templateUrl: './area-matrix.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ComplianceAreaMatrixComponent {
  /** The header groups, in column order. */
  groups: AreaMatrixGroup[] = [];
  /** Every column, flattened in the groups' order. */
  columns: AreaMatrixTypeModel[] = [];

  @Input() rows: AreaMatrixRowModel[] = [];

  @Input() set types(types: AreaMatrixTypeModel[]) {
    this.groups = groupMatrixColumns(types ?? []);
    this.columns = this.groups.flatMap(g => g.types);
  }

  @Input() editable = false;
  @Input() draft: AreaMatrixDraft = {};

  /** The checkbox of a cell. */
  @Output() cellToggle = new EventEmitter<AreaMatrixCellEvent>();
  /** The count of a cell: its dialog. */
  @Output() cellOpen = new EventEmitter<AreaMatrixCellEvent>();
  /** A type's name: set or clear the column on every shown row. */
  @Output() columnToggle = new EventEmitter<AreaMatrixTypeModel>();
  /** "Kopiér række". */
  @Output() rowCopy = new EventEmitter<AreaMatrixRowModel>();

  readonly count = matrixCount;
  readonly addressLine = matrixAddressLine;

  target(row: AreaMatrixRowModel, typeId: number): number {
    return draftTarget(this.draft, row, typeId);
  }

  /** Blue: more than now; red: fewer than now (Skallen). */
  change(row: AreaMatrixRowModel, typeId: number): 'add' | 'remove' | null {
    const delta = this.target(row, typeId) - matrixCount(row, typeId);
    if (delta > 0) {
      return 'add';
    }
    return delta < 0 ? 'remove' : null;
  }

  /** Skallen's light blue and red. Inline, as the rest of this table's look (SCSS lives in the host). */
  cellBackground(change: 'add' | 'remove' | null): string | null {
    if (change === 'add') {
      return '#e3f0fd';
    }
    return change === 'remove' ? '#fde7e7' : null;
  }
}
