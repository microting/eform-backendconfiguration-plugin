import {Routes} from '@angular/router';
import {ComplianceAreasPageComponent} from './components/areas-page/areas-page.component';
import {CompliancePlanningSetupsPageComponent} from './components/planning-setups-page/planning-setups-page.component';
import {ComplianceControlEditorPageComponent} from './components/control-editor-page/control-editor-page.component';
import {ComplianceProgramPageComponent} from './components/program-page/program-page.component';
import {ComplianceSharedCalendarViewerComponent} from './components/shared-calendar-viewer/shared-calendar-viewer.component';
import {ComplianceSharedCalendarsPageComponent} from './components/shared-calendars-page/shared-calendars-page.component';
import {ComplianceReportsPageComponent} from './components/reports-page/reports-page.component';
import {ComplianceRunPageComponent} from './components/run-page/run-page.component';
import {ComplianceStatusSetPageComponent} from './components/status-set-page/status-set-page.component';
import {ComplianceStatusPageComponent} from './components/status-page/status-page.component';
import {ComplianceTemplateEditorComponent} from './components/template-editor/template-editor.component';
import {ComplianceTemplatesPageComponent} from './components/templates-page/templates-page.component';
import {ComplianceControlSetsService} from './services/compliance-control-sets.service';
import {ComplianceRolloutsService} from './services/compliance-rollouts.service';

/**
 * Behind AuthGuard, IsAdminGuard and complianceModuleGuard (backend-configuration-pn.routing.ts). The part 3
 * services are provided here, for the module's pages only.
 */
export const routes: Routes = [
  {
    path: '',
    providers: [ComplianceControlSetsService, ComplianceRolloutsService],
    children: [
      {path: '', pathMatch: 'full', redirectTo: 'templates'},
      {path: 'templates', component: ComplianceTemplatesPageComponent},
      {path: 'templates/:id', component: ComplianceTemplateEditorComponent},
      {path: 'program', component: ComplianceProgramPageComponent},
      {path: 'program/new', component: ComplianceControlEditorPageComponent},
      {path: 'program/:id/edit', component: ComplianceControlEditorPageComponent},
      {path: 'program/run/:setId', component: ComplianceRunPageComponent},
      {path: 'planning', component: CompliancePlanningSetupsPageComponent},
      {path: 'areas', component: ComplianceAreasPageComponent},
      {path: 'calendar', component: ComplianceSharedCalendarsPageComponent},
      {path: 'calendar/:propertyId', component: ComplianceSharedCalendarViewerComponent},
      {path: 'status', component: ComplianceStatusPageComponent},
      {path: 'status/:setId', component: ComplianceStatusSetPageComponent},
      {path: 'reports', component: ComplianceReportsPageComponent},
    ],
  },
];
