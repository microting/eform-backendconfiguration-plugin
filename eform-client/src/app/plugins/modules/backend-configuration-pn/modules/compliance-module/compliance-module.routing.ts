import {Component} from '@angular/core';
import {Routes} from '@angular/router';

/** Placeholder page until the template list arrives. */
@Component({
  selector: 'app-compliance-module-placeholder',
  standalone: true,
  template: '<h1>Compliance (ny)</h1>',
})
export class ComplianceModulePlaceholderComponent {}

export const routes: Routes = [
  {path: '', pathMatch: 'full', redirectTo: 'templates'},
  {path: 'templates', component: ComplianceModulePlaceholderComponent},
];
