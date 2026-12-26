import {ChangeDetectionStrategy, Component, Input} from '@angular/core';
import {TranslatePipe} from '@ngx-translate/core';
import {
  AreaMatrixGroup,
  AreaMatrixRowModel,
  AreaMatrixTypeModel,
  groupMatrixColumns,
  matrixAddressLine,
  matrixCount,
} from '../../models/compliance-area-matrix.models';

/**
 * The Opsætning matrix (R5): properties × area types, grouped Stalde, Rum and Udendørs, a count per cell (0 shows
 * empty) and "+n uden type" at the end of each row. Presentational: the page loads the data. Read only in R5; the
 * bulk apply (N3) builds its editable cells on this component.
 */
@Component({
  selector: 'app-compliance-area-matrix',
  imports: [TranslatePipe],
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

  readonly count = matrixCount;
  readonly addressLine = matrixAddressLine;
}
