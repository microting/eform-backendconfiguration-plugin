import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {WorkerFunctionsModel, WorkerFunctionsRow} from '../../models/compliance-worker-functions.models';
import {ComplianceRoleRightsService} from '../../services/compliance-role-rights.service';
import {ComplianceWorkerFunctionsService} from '../../services/compliance-worker-functions.service';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceRoleRightsToggleComponent} from '../role-rights-toggle/role-rights-toggle.component';
import {ComplianceWorkerFunctionsPageComponent} from './worker-functions-page.component';

const ROW: WorkerFunctionsRow = {
  siteId: 1, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '1021', roleId: 4,
  roleName: 'Afsnitsleder', tagIds: [], compliance: true, adhoc: false, archive: false, halebid: false,
  chemical: false, timeRegistration: false, locks: {},
};

/** R17a in Opsætning: the Rolle-rettigheder toggle and "Leder (fra rollen)". */
describe('ComplianceWorkerFunctionsPageComponent, Rolle-rettigheder (R17a)', () => {
  let fixture: ComponentFixture<ComplianceWorkerFunctionsPageComponent>;
  let model: WorkerFunctionsModel;
  let functions: {get: ReturnType<typeof vi.fn>; apply: ReturnType<typeof vi.fn>};
  let roleRights: {preview: ReturnType<typeof vi.fn>; set: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    window.sessionStorage.clear();
    functions = {get: vi.fn(() => of({success: true, message: '', model: structuredClone(model)})), apply: vi.fn()};
    roleRights = {
      preview: vi.fn(() => of({success: true, message: '', model: {enabled: false, workers: []}})),
      set: vi.fn(() => of({success: true, message: ''})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerFunctionsPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]),
        {provide: MatDialog, useValue: {open: vi.fn(() => ({afterClosed: () => of(true)}))}},
        {provide: ComplianceWorkersService, useValue: {roles: () => of({success: true, model: []})}},
        {provide: ComplianceWorkerGroupsService, useValue: {list: () => of({success: true, model: {groups: []}})}},
      ],
    });
    TestBed.overrideComponent(ComplianceWorkerFunctionsPageComponent, {
      set: {providers: [{provide: ComplianceWorkerFunctionsService, useValue: functions}]},
    });
    TestBed.overrideComponent(ComplianceRoleRightsToggleComponent, {
      set: {providers: [{provide: ComplianceRoleRightsService, useValue: roleRights}]},
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    window.sessionStorage.clear();
  });

  function render(): void {
    fixture = TestBed.createComponent(ComplianceWorkerFunctionsPageComponent);
    detectChanges(fixture);
  }

  const el = (): HTMLElement => fixture.nativeElement;
  const sub = () => el().querySelector('#complianceWorkerFunctionsRow-1 .worker-function-sub')?.textContent
    ?.replace(/\s+/g, ' ').trim();

  it('switch off: the toggle shows off and no row says "Leder (fra rollen)"', () => {
    model = {draftScope: 'abc', roleRightsEnabled: false, rows: [{...ROW, roleLeader: false}]};
    render();
    expect(el().querySelector('#complianceRoleRightsToggle button')?.getAttribute('aria-checked')).toBe('false');
    expect(sub()).toBe('MLU · Afsnitsleder');
  });

  it('switch on: a role leader without a tick shows "Leder (fra rollen)"', () => {
    model = {draftScope: 'abc', roleRightsEnabled: true, rows: [{...ROW, roleLeader: true}]};
    render();
    expect(el().querySelector('#complianceRoleRightsToggle button')?.getAttribute('aria-checked')).toBe('true');
    expect(sub()).toBe('MLU · Afsnitsleder · Leder (fra rollen)');
  });

  it('a server without the switch shows no toggle', () => {
    model = {draftScope: 'abc', rows: [ROW]};
    render();
    expect(el().querySelector('#complianceRoleRights')).toBeNull();
  });

  it('turning the switch on reads the matrix again', () => {
    model = {draftScope: 'abc', roleRightsEnabled: false, rows: [ROW]};
    render();
    (el().querySelector('#complianceRoleRightsToggle button') as HTMLButtonElement).click();
    detectChanges(fixture);
    expect(roleRights.set).toHaveBeenCalledWith(true);
    expect(functions.get).toHaveBeenCalledTimes(2);
  });
});
