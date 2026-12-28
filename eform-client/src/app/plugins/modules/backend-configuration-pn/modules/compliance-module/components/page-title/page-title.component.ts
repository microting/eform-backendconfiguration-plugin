import {Component, Input} from '@angular/core';
import {MatIcon} from '@angular/material/icon';

/**
 * A page heading of the module as in Skallen: an h1 with the page's icon before its text
 * (`<h1 appCompliancePageTitle icon="verified">…</h1>`). The size matches the sub-header's h2, so the header row keeps
 * its height.
 */
@Component({
  selector: 'h1[appCompliancePageTitle]',
  imports: [MatIcon],
  template: '<mat-icon class="compliance-page-title__icon" aria-hidden="true">{{ icon }}</mat-icon><ng-content></ng-content>',
  host: {class: 'compliance-page-title d-flex align-items-center gap-12'},
  styles: [`
    :host {
      margin: 0;
      color: var(--text-header, #0F1316);
      font-size: var(--Header-size-md, 24px);
      font-weight: 600;
      line-height: var(--Header-line-height-md, 32px);
    }
    .compliance-page-title__icon { color: var(--md-primary); flex: none; }
  `],
})
export class CompliancePageTitleComponent {
  /** A Material Symbols name, e.g. "verified" for Egenkontrol. */
  @Input({required: true}) icon!: string;
}
