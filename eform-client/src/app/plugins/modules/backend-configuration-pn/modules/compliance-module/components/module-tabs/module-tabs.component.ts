import {Component, Input, inject} from '@angular/core';
import {Router} from '@angular/router';
import {MatIcon} from '@angular/material/icon';
import {MatTabLink, MatTabNav, MatTabNavPanel} from '@angular/material/tabs';
import {TranslatePipe} from '@ngx-translate/core';

/** Where the module lives in the app. */
export const COMPLIANCE_MODULE_URL = '/plugins/backend-configuration-pn/compliance-module';

/** The pages of Egenkontrol. Tjeklister, Ejendomme and Medarbejdere are menu entries of their own, without tabs. */
export type ComplianceModuleTab = 'program' | 'planning' | 'calendar' | 'status' | 'reports';

/** The tabs that show one property and read it from `?propertyId=`. */
const PROPERTY_TABS: ComplianceModuleTab[] = ['planning'];

/**
 * The module's underlined tabs (P1). The host's tab overrides target mat-tab-group only, so a nav bar sets Material's
 * tab tokens itself (blue label and underline, as Skallen's tabs). Shared by Egenkontrol's tabs and the property card's.
 */
export const COMPLIANCE_TAB_STYLES = `
    :host {
      --mat-tab-active-indicator-color: var(--md-primary);
      --mat-tab-active-focus-indicator-color: var(--md-primary);
      --mat-tab-active-hover-indicator-color: var(--md-primary);
      --mat-tab-active-label-text-color: var(--md-primary);
      --mat-tab-active-focus-label-text-color: var(--md-primary);
      --mat-tab-active-hover-label-text-color: var(--md-primary);
      --mat-tab-inactive-label-text-color: var(--md-on-surface-variant);
      --mat-tab-label-text-size: 15px;
    }
    .compliance-module-tab__icon { margin-right: 8px; }
  `;

/**
 * The tabs of Egenkontrol (Program, Planlægning, Kalender, Status, Rapporter), underlined and with Skallen's icons.
 * Only those five pages show them.
 * Plain links that navigate through the router, so a page renders them without RouterLink's wiring. A page with a
 * chosen property passes it, and the tab that shows one property ("Planlægning") opens on it. Clicking the active tab
 * does nothing while the address is the tab's own page; from any other address it opens the tab's page.
 */
@Component({
  selector: 'app-compliance-module-tabs',
  imports: [MatIcon, MatTabLink, MatTabNav, MatTabNavPanel, TranslatePipe],
  templateUrl: './module-tabs.component.html',
  styles: [COMPLIANCE_TAB_STYLES],
})
export class ComplianceModuleTabsComponent {
  private router = inject(Router);

  @Input() active: ComplianceModuleTab = 'program';
  /** The property the page shows; null when it shows none. */
  @Input() propertyId: number | null = null;

  readonly tabs: {tab: ComplianceModuleTab; icon: string; label: string}[] = [
    {tab: 'program', icon: 'tune', label: 'Compliance module: Program'},
    {tab: 'planning', icon: 'event_note', label: 'Compliance module: Planning'},
    {tab: 'calendar', icon: 'calendar_month', label: 'Compliance module: Calendar'},
    {tab: 'status', icon: 'account_tree', label: 'Compliance module: Status'},
    {tab: 'reports', icon: 'description', label: 'Compliance module: Reports'},
  ];

  url(tab: ComplianceModuleTab): string {
    return `${COMPLIANCE_MODULE_URL}/${tab}`;
  }

  /** The tab's address, with the property for the tabs that show one. */
  href(tab: ComplianceModuleTab): string {
    const propertyId = this.propertyIdFor(tab);
    return propertyId === null ? this.url(tab) : `${this.url(tab)}?propertyId=${propertyId}`;
  }

  open(event: Event, tab: ComplianceModuleTab): void {
    event.preventDefault();
    if (tab === this.active && this.isOnOwnPage(tab)) {
      return;
    }
    const propertyId = this.propertyIdFor(tab);
    if (propertyId === null) {
      this.router.navigate([this.url(tab)]);
    } else {
      this.router.navigate([this.url(tab)], {queryParams: {propertyId}});
    }
  }

  /**
   * Whether the current address is the tab's own page. The query string, fragment and a trailing slash are
   * ignored.
   */
  private isOnOwnPage(tab: ComplianceModuleTab): boolean {
    const path = (this.router.url ?? '').split(/[?#]/)[0].replace(/\/+$/, '');
    return path === this.url(tab);
  }

  private propertyIdFor(tab: ComplianceModuleTab): number | null {
    return PROPERTY_TABS.includes(tab) ? this.propertyId : null;
  }
}
