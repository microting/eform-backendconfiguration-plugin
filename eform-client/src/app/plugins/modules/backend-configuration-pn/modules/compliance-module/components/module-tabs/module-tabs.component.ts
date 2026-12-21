import {Component, Input, inject} from '@angular/core';
import {Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';

/** Where the module lives in the app. */
export const COMPLIANCE_MODULE_URL = '/plugins/backend-configuration-pn/compliance-module';

export type ComplianceModuleTab = 'templates' | 'program' | 'planning' | 'calendar' | 'status' | 'reports';

/**
 * The module's own tabs, "Skabeloner", "Program", "Planlægning", "Kalender", "Status" and "Rapporter" (the navigation
 * menu keeps its single entry).
 * Plain links that navigate through the router, so a page renders them without RouterLink's wiring.
 */
@Component({
  selector: 'app-compliance-module-tabs',
  imports: [TranslatePipe],
  templateUrl: './module-tabs.component.html',
})
export class ComplianceModuleTabsComponent {
  private router = inject(Router);

  @Input() active: ComplianceModuleTab = 'templates';

  readonly tabs: {tab: ComplianceModuleTab; label: string}[] = [
    {tab: 'templates', label: 'Compliance module: Templates'},
    {tab: 'program', label: 'Compliance module: Program'},
    {tab: 'planning', label: 'Compliance module: Planning'},
    {tab: 'calendar', label: 'Compliance module: Calendar'},
    {tab: 'status', label: 'Compliance module: Status'},
    {tab: 'reports', label: 'Compliance module: Reports'},
  ];

  url(tab: ComplianceModuleTab): string {
    return `${COMPLIANCE_MODULE_URL}/${tab}`;
  }

  open(event: Event, tab: ComplianceModuleTab): void {
    event.preventDefault();
    if (tab !== this.active) {
      this.router.navigate([this.url(tab)]);
    }
  }
}
