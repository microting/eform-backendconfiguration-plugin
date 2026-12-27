import {Component, Input, inject} from '@angular/core';
import {Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';

/** Where the module lives in the app. */
export const COMPLIANCE_MODULE_URL = '/plugins/backend-configuration-pn/compliance-module';

export type ComplianceModuleTab =
  'templates' | 'program' | 'planning' | 'areas' | 'calendar' | 'status' | 'reports' | 'workers' | 'properties';

/** The tabs that show one property and read it from `?propertyId=`. */
const PROPERTY_TABS: ComplianceModuleTab[] = ['planning', 'areas'];

/**
 * The module's own tabs, in the order of `tabs` (the navigation menu keeps its single entry). Grupper has no tab: it
 * is reached from Medarbejdere.
 * Plain links that navigate through the router, so a page renders them without RouterLink's wiring. A page with a
 * chosen property passes it, and the tabs that show one property ("Planlægning", "Områder") open on it. Clicking the
 * active tab does nothing on its own page; on one of its sub-pages it goes back to the tab's page.
 */
@Component({
  selector: 'app-compliance-module-tabs',
  imports: [TranslatePipe],
  templateUrl: './module-tabs.component.html',
})
export class ComplianceModuleTabsComponent {
  private router = inject(Router);

  @Input() active: ComplianceModuleTab = 'templates';
  /** The property the page shows; null when it shows none. */
  @Input() propertyId: number | null = null;

  readonly tabs: {tab: ComplianceModuleTab; label: string}[] = [
    {tab: 'templates', label: 'Compliance module: Templates'},
    {tab: 'program', label: 'Compliance module: Program'},
    {tab: 'planning', label: 'Compliance module: Planning'},
    {tab: 'areas', label: 'Compliance module: Areas'},
    {tab: 'calendar', label: 'Compliance module: Calendar'},
    {tab: 'status', label: 'Compliance module: Status'},
    {tab: 'reports', label: 'Compliance module: Reports'},
    {tab: 'workers', label: 'Compliance workers: Workers'},
    {tab: 'properties', label: 'Compliance properties: Properties'},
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
   * Whether the current address is the tab's own page, not one of its sub-pages (e.g. "Ejendomme" on
   * properties/setup or a property card). The query string, fragment and a trailing slash are ignored.
   */
  private isOnOwnPage(tab: ComplianceModuleTab): boolean {
    const path = (this.router.url ?? '').split(/[?#]/)[0].replace(/\/+$/, '');
    return path === this.url(tab);
  }

  private propertyIdFor(tab: ComplianceModuleTab): number | null {
    return PROPERTY_TABS.includes(tab) ? this.propertyId : null;
  }
}
