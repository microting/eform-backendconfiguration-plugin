import {describe, expect, it} from 'vitest';
import {ComplianceAreasPageComponent} from './components/areas-page/areas-page.component';
import {CompliancePlanningSetupsPageComponent} from './components/planning-setups-page/planning-setups-page.component';
import {ComplianceControlEditorPageComponent} from './components/control-editor-page/control-editor-page.component';
import {ComplianceProgramPageComponent} from './components/program-page/program-page.component';
import {ComplianceSharedCalendarViewerComponent} from './components/shared-calendar-viewer/shared-calendar-viewer.component';
import {ComplianceSharedCalendarsPageComponent} from './components/shared-calendars-page/shared-calendars-page.component';
import {ComplianceReportsPageComponent} from './components/reports-page/reports-page.component';
import {ComplianceRunPageComponent} from './components/run-page/run-page.component';
import {ComplianceStatusPageComponent} from './components/status-page/status-page.component';
import {ComplianceStatusSetPageComponent} from './components/status-set-page/status-set-page.component';
import {ComplianceTemplateEditorComponent} from './components/template-editor/template-editor.component';
import {ComplianceTemplatesPageComponent} from './components/templates-page/templates-page.component';
import {routes} from './compliance-module.routing';
import {ComplianceControlSetsService} from './services/compliance-control-sets.service';
import {ComplianceRolloutsService} from './services/compliance-rollouts.service';

describe('compliance-module routes', () => {
  it('keep templates, add program and areas, and provide the part 3 services to every page of the module', () => {
    expect(routes).toHaveLength(1);
    const [module] = routes;
    expect(module.path).toBe('');
    expect(module.providers).toEqual([ComplianceControlSetsService, ComplianceRolloutsService]);
    expect(module.children!.map(r => [r.path, r.component ?? r.redirectTo])).toEqual([
      ['', 'templates'],
      ['templates', ComplianceTemplatesPageComponent],
      ['templates/:id', ComplianceTemplateEditorComponent],
      ['program', ComplianceProgramPageComponent],
      ['program/new', ComplianceControlEditorPageComponent],
      ['program/:id/edit', ComplianceControlEditorPageComponent],
      ['program/run/:setId', ComplianceRunPageComponent],
      ['planning', CompliancePlanningSetupsPageComponent],
      ['areas', ComplianceAreasPageComponent],
      ['calendar', ComplianceSharedCalendarsPageComponent],
      ['calendar/:propertyId', ComplianceSharedCalendarViewerComponent],
      ['status', ComplianceStatusPageComponent],
      ['status/:setId', ComplianceStatusSetPageComponent],
      ['reports', ComplianceReportsPageComponent],
    ]);
  });
});
