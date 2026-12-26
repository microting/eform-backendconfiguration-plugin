import {ChangeDetectionStrategy, Component, EventEmitter, Input, Output} from '@angular/core';
import {TranslatePipe} from '@ngx-translate/core';

/**
 * The bar of an Opsætning draft (N3, shared with R12): "+n · −m i kladden på k ‹ejendomme› · kladde, ikke overført
 * endnu", "Fortryd ændringer" and "Godkend og overfør"; with no change, that nothing is transferred before approval.
 */
@Component({
  selector: 'app-compliance-draft-bar',
  imports: [TranslatePipe],
  templateUrl: './draft-bar.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ComplianceDraftBarComponent {
  @Input() plus = 0;
  @Input() minus = 0;
  /** How many rows (properties, employees) the draft touches. */
  @Input() scopeCount = 0;
  /** The translation key of the counted word, e.g. 'Compliance draft bar: properties'. */
  @Input() scopeLabel = '';
  /** While an apply runs, both buttons are off. */
  @Input() busy = false;

  @Output() undo = new EventEmitter<void>();
  @Output() approve = new EventEmitter<void>();

  get hasChanges(): boolean {
    return this.plus > 0 || this.minus > 0;
  }
}
