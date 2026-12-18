import {Routes} from '@angular/router';
import {ComplianceTemplateEditorComponent} from './components/template-editor/template-editor.component';
import {ComplianceTemplatesPageComponent} from './components/templates-page/templates-page.component';
import {CompliancePlanningPageComponent} from './components/planning-page/planning-page.component';

/** Behind AuthGuard, IsAdminGuard and complianceModuleGuard (backend-configuration-pn.routing.ts). */
export const routes: Routes = [
  {path: '', pathMatch: 'full', redirectTo: 'templates'},
  {path: 'templates', component: ComplianceTemplatesPageComponent},
  {path: 'templates/:id', component: ComplianceTemplateEditorComponent},
  {path: 'planning', component: CompliancePlanningPageComponent},
];
