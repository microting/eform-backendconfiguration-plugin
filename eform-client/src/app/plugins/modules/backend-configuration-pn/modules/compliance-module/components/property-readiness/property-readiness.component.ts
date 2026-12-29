import {Component, OnChanges, SimpleChanges, input, output} from '@angular/core';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {
  PropertyReadinessKey,
  PropertyReadinessModel,
  READINESS_ITEM_KEYS,
} from '../../models/compliance-property-readiness.models';

/**
 * "Klar til drift: n af m" on the property card (N5), as Skallen's full-width card: a bar (green once all is there), and
 * one row per item with a tick, or the item's button while it is missing. Open when something is missing, closed when
 * all is there (Skallen); the header toggles it. The page acts on the buttons.
 */
@Component({
  selector: 'app-compliance-property-readiness',
  imports: [MatIcon, TranslatePipe],
  templateUrl: './property-readiness.component.html',
})
export class CompliancePropertyReadinessComponent implements OnChanges {
  readonly readiness = input.required<PropertyReadinessModel>();
  readonly act = output<PropertyReadinessKey>();

  readonly itemKeys = READINESS_ITEM_KEYS;
  open = false;

  ngOnChanges(changes: SimpleChanges): void {
    // The first answer decides; a later read (after a save) keeps what the user chose.
    if (changes['readiness']?.firstChange) {
      this.open = !this.ready;
    }
  }

  /** The bar's fill, 0–100. */
  get percent(): number {
    const r = this.readiness();
    return r.readyTotal ? Math.round(100 * r.readyCount / r.readyTotal) : 0;
  }

  get ready(): boolean {
    const r = this.readiness();
    return r.readyCount === r.readyTotal;
  }
}
