import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  WorkerFunctionsModel,
  WorkerFunctionsRow,
  followsRoleStandard,
} from '../../models/compliance-worker-functions.models';
import {ComplianceRoleRightsService} from '../../services/compliance-role-rights.service';
import {ComplianceWorkerFunctionsService} from '../../services/compliance-worker-functions.service';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceRoleRightsToggleComponent} from '../role-rights-toggle/role-rights-toggle.component';
import {ComplianceWorkerFunctionsPageComponent} from './worker-functions-page.component';

/** A Medarbejder (standard: Adhoc) with Adhoc from the standard and Arkiv as an own choice. */
const ROW: WorkerFunctionsRow = {
  siteId: 1, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '1021', roleId: 5,
  roleName: 'Medarbejder', tagIds: [], compliance: true, adhoc: true, archive: true, halebid: false,
  chemical: false, timeRegistration: false, locks: {}, roleStandard: ['adhoc'], ownChoice: ['archive'],
};

/** R17b in Opsætning: "· standard" after a tick that follows the role's standard. */
describe('ComplianceWorkerFunctionsPageComponent, role standards (R17b)', () => {
  let fixture: ComponentFixture<ComplianceWorkerFunctionsPageComponent>;
  let model: WorkerFunctionsModel;

  beforeEach(() => {
    window.sessionStorage.clear();
    const functions = {get: vi.fn(() => of({success: true, message: '', model: structuredClone(model)})), apply: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerFunctionsPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]),
        {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: ComplianceWorkersService, useValue: {roles: () => of({success: true, model: []})}},
        {provide: ComplianceWorkerGroupsService, useValue: {list: () => of({success: true, model: {groups: []}})}},
      ],
    });
    TestBed.overrideComponent(ComplianceWorkerFunctionsPageComponent, {
      set: {providers: [{provide: ComplianceWorkerFunctionsService, useValue: functions}]},
    });
    TestBed.overrideComponent(ComplianceRoleRightsToggleComponent, {
      set: {providers: [{provide: ComplianceRoleRightsService, useValue: {preview: vi.fn(), set: vi.fn()}}]},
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

  const cell = (fn: string) => fixture.nativeElement
    .querySelector(`#complianceWorkerFunctionsRow-1 .worker-function-cell[data-fn="${fn}"]`) as HTMLElement;
  const marked = (fn: string) => cell(fn).querySelector('.worker-function-standard')?.textContent
    ?.replace(/\s+/g, ' ').trim() ?? null;
  const click = (fn: string) => {
    cell(fn).querySelector<HTMLInputElement>('input')!.click();
    detectChanges(fixture);
  };

  it('switch on: a function with no own choice shows "· standard", an own choice shows only the tick', () => {
    model = {draftScope: 'abc', roleRightsEnabled: true, rows: [ROW]};
    render();
    expect(marked('adhoc')).toBe('· standard');
    expect(marked('archive')).toBeNull();
    expect(marked('chemical')).toBe('· standard');
  });

  it('ticking a cell back to the standard shows "· standard", and away from it hides it', () => {
    model = {draftScope: 'abc', roleRightsEnabled: true, rows: [ROW]};
    render();
    click('archive');
    expect(marked('archive'), 'Arkiv off is the standard again').toBe('· standard');
    click('adhoc');
    expect(marked('adhoc'), 'Adhoc off differs from the standard').toBeNull();
  });

  it('switch off, or a worker without a standard, shows nothing extra', () => {
    model = {draftScope: 'abc', roleRightsEnabled: false, rows: [{...ROW, roleStandard: null, ownChoice: []}]};
    render();
    expect(fixture.nativeElement.querySelector('.worker-function-standard')).toBeNull();
  });

  it('followsRoleStandard: unchanged reads the own choices, a draft value compares with the standard', () => {
    expect(followsRoleStandard(ROW, 'adhoc', true)).toBe(true);
    expect(followsRoleStandard(ROW, 'archive', true)).toBe(false);
    expect(followsRoleStandard(ROW, 'archive', false)).toBe(true);
    expect(followsRoleStandard(ROW, 'chemical', true)).toBe(false);
    expect(followsRoleStandard({...ROW, roleStandard: undefined}, 'adhoc', true)).toBe(false);
  });
});
