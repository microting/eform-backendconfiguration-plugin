import {Component, OnChanges, SimpleChanges, input, output} from '@angular/core';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {
  PropertyReadinessKey,
  PropertyReadinessModel,
  READINESS_ITEM_KEYS,
} from '../../models/compliance-property-readiness.models';

/**
 * "Klar til drift: n af m" on the property card (N5): a bar, and the items with a tick, or the item's button while it
 * is missing. Open when something is missing, closed when all is there (Skallen); the header toggles it. The page
 * acts on the buttons.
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

  get ready(): boolean {
    const r = this.readiness();
    return r.readyCount === r.readyTotal;
  }
}
