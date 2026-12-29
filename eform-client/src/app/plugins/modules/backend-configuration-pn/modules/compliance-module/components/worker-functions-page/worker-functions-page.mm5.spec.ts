import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {WorkerFunctionsModel, workerSetupInitials} from '../../models/compliance-worker-functions.models';
import {ComplianceWorkerFunctionsService} from '../../services/compliance-worker-functions.service';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceWorkerFunctionsPageComponent} from './worker-functions-page.component';

const MODEL: WorkerFunctionsModel = {
  draftScope: 'mm5',
  rows: [
    {siteId: 1, firstName: '3', lastName: 'Skift', initials: null, employeeNo: '', roleId: 5, roleName: 'Medarbejder',
      tagIds: [], compliance: true, adhoc: false, archive: false, halebid: false, chemical: false,
      timeRegistration: false, locks: {}},
    {siteId: 2, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '1021', roleId: null,
      roleName: null, tagIds: [], compliance: false, adhoc: false, archive: false, halebid: false, chemical: false,
      timeRegistration: false, locks: {}},
  ],
};

describe('workerSetupInitials (MM-5)', () => {
  it('uses the profile initials, else the first letters of the names, else a dash', () => {
    expect(workerSetupInitials({firstName: 'Mette', lastName: 'Lund', initials: 'MLU'})).toBe('MLU');
    expect(workerSetupInitials({firstName: '3', lastName: 'Skift', initials: null})).toBe('3S');
    expect(workerSetupInitials({firstName: 'bruger', lastName: 'test'})).toBe('BT');
    expect(workerSetupInitials({firstName: 'Signe', lastName: '', initials: ''})).toBe('S');
    expect(workerSetupInitials({firstName: ' ', lastName: '', initials: null})).toBe('—');
  });
});

describe('ComplianceWorkerFunctionsPageComponent, the MM-5 look', () => {
  let fixture: ComponentFixture<ComplianceWorkerFunctionsPageComponent>;

  beforeEach(() => {
    window.sessionStorage.clear();
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerFunctionsPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]), {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: ComplianceWorkersService, useValue: {roles: () => of({success: true, model: [
          {id: 5, key: 'employee', name: 'Medarbejder', sortOrder: 5, isLeader: false}]})}},
        {provide: ComplianceWorkerGroupsService, useValue: {list: () => of({success: true, model: {groups: []}})}},
      ],
    });
    TestBed.overrideComponent(ComplianceWorkerFunctionsPageComponent, {
      set: {providers: [{provide: ComplianceWorkerFunctionsService, useValue: {
        get: vi.fn(() => of({success: true, message: '', model: structuredClone(MODEL)})), apply: vi.fn(),
      }}]},
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceWorkerFunctionsPageComponent);
    detectChanges(fixture);
  });

  afterEach(() => {
    fixture?.destroy();
    window.sessionStorage.clear();
    vi.restoreAllMocks();
  });

  const el = (): HTMLElement => fixture.nativeElement;
  const text = (selector: string) => (el().querySelector(selector) as HTMLElement | null)?.textContent
    ?.replace(/\s+/g, ' ').trim() ?? null;

  it('shows "INI · rolle" in the mono sub-line, with initials from the name when the profile has none', () => {
    expect(text('#complianceWorkerFunctionsRow-1 .worker-function-sub')).toBe('3S · Medarbejder');
    expect(text('#complianceWorkerFunctionsRow-2 .worker-function-sub')).toBe('MLU');
    expect(el().querySelector('#complianceWorkerFunctionsRow-1 .worker-function-sub')!.classList)
      .toContain('mono');
  });

  it('has placeholder filters in one row: no labels, "Rolle: alle" and "Gruppe: alle"', () => {
    const filters = el().querySelector('#complianceWorkerFunctionsFilters') as HTMLElement;
    expect(filters.querySelectorAll('label').length).toBe(0);
    const role = el().querySelector('#complianceWorkerFunctionsRole') as HTMLSelectElement;
    const group = el().querySelector('#complianceWorkerFunctionsGroup') as HTMLSelectElement;
    expect(role.getAttribute('aria-label')).toBe('Rolle');
    expect(role.options[0].textContent!.trim()).toBe('Rolle: alle');
    expect(group.getAttribute('aria-label')).toBe('Gruppe');
    expect(group.options[0].textContent!.trim()).toBe('Gruppe: alle');
    expect((el().querySelector('#complianceWorkerFunctionsSearch') as HTMLInputElement).getAttribute('aria-label'))
      .toBe('Søg');
    expect(text('#complianceWorkerFunctionsShown')).toBe('2 af 2 medarbejdere');
  });

  it('uses the shared sticky bar after the card and the hover-only copy icon', () => {
    const bar = el().querySelector('app-compliance-draft-bar') as HTMLElement;
    expect(bar.classList).toContain('compliance-draft-bar');
    expect(bar.closest('mat-card')).toBeNull();
    const copy = el().querySelector('#complianceWorkerFunctionsCopy-1') as HTMLElement;
    expect(copy.classList).toContain('compliance-setup-copy');
    expect(copy.classList).not.toContain('btn-icon');
  });
});
