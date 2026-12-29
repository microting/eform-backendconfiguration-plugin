import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {AppSettingsStateService} from 'src/app/modules/application-settings/components/store';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {BackendConfigurationPnPropertiesService} from '../../../../services/backend-configuration-pn-properties.service';
import {WorkerListRow} from '../../models/compliance-workers.models';
import {CompliancePropertiesService} from '../../services/compliance-properties.service';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceWorkersPageComponent} from './workers-page.component';

const BASE: WorkerListRow = {
  siteId: 1, firstName: '3', lastName: 'Skift', initials: null, employeeNo: '', roleId: null, roleName: null,
  phone: '', email: '', timeRegistrationEnabled: false, tags: [], properties: [], functionsOn: 2, functionsTotal: 6,
  functions: ['compliance', 'adhoc'], languageCode: 'da', hireDate: null, hireDateMissing: true,
  referencePeriodMonths: null, resignedAt: '2026-11-30', resignReason: 3, resignReasonText: null,
};
const ROWS: WorkerListRow[] = [
  BASE,
  {...BASE, siteId: 2, firstName: 'bruger', lastName: 'test', initials: 'BT', employeeNo: '1042',
    tags: [{id: 7, name: 'Team 1'}], properties: [{id: 9, name: 'TEST PERFORMANCE', city: null}],
    referencePeriodMonths: 4},
  {...BASE, siteId: 3, firstName: 'fsfdaf', lastName: 'sfsfdf', functionsOn: 1, functions: ['compliance'],
    properties: [{id: 4, name: 'Hedegård', city: 'Vejen'}, {id: 5, name: 'Mosegård', city: null},
      {id: 6, name: 'Skovly', city: 'Vejen'}], referencePeriodMonths: 12},
  {...BASE, siteId: 4, firstName: 'Uden', lastName: 'By', functions: undefined,
    properties: [{id: 5, name: 'Mosegård', city: null}, {id: 7, name: 'Engly', city: null}]},
];

/** The Ophørte tab's Ejendomme cell is MM-1's: one property by name, several grouped by town behind a link. */
describe('ComplianceWorkersPageComponent (Ophørte Ejendomme)', () => {
  let fixture: ComponentFixture<ComplianceWorkersPageComponent>;
  let list: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    list = vi.fn(() => of({success: true, message: '', model: {rows: structuredClone(ROWS), activeCount: 32, resignedCount: 2}}));
    TestBed.configureTestingModule({
      imports: [ComplianceWorkersPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceWorkersService, useValue: {list, roles: vi.fn(() => of({success: true, message: '', model: []}))}},
        {provide: BackendConfigurationPnPropertiesService, useValue: {
          getAllPropertiesDictionary: vi.fn(() => of({success: true, message: '', model: []})),
        }},
        {provide: CompliancePropertiesService, useValue: {list: vi.fn(() => of({success: true, message: '', model: {items: []}}))}},
        {provide: ComplianceWorkerGroupsService, useValue: {
          ensureMiljoeteam: vi.fn(() => of({success: true, message: '', model: null})),
          list: vi.fn(() => of({success: true, message: '', model: {groups: []}})),
        }},
        {provide: AppSettingsStateService, useValue: {
          getLanguages: vi.fn(() => of({success: true, message: '', model: {languages: []}})),
        }},
        {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: Router, useValue: {navigate: vi.fn()}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    vi.spyOn(MatTooltip.prototype, 'show').mockImplementation(() => undefined);
  });

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
    document.querySelector('.cdk-overlay-container')?.replaceChildren();
  });

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceWorkersPageComponent);
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (el: Element | null) => el?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const row = (siteId: number) => q(`#complianceWorkersTable tr[data-site-id="${siteId}"]`)!;

  async function renderResigned(): Promise<void> {
    await render();
    q<HTMLElement>('#complianceWorkersTab-resigned')!.click();
    await settle();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({tab: 'resigned'}));
  }

  it('shows one property by its name, several grouped by town or counted, none as "—"', async () => {
    await renderResigned();

    const cell = (siteId: number) => row(siteId).querySelector('.complianceWorkerProperties')!;
    expect(text(cell(1))).toBe('—');
    expect(text(cell(2))).toBe('TEST PERFORMANCE');
    expect(cell(2).querySelector('a')).toBeNull();
    expect(text(cell(3))).toBe('Vejen 2 · Uden by 1');
    expect(text(cell(4))).toBe('2 ejendomme');
  });

  it('opens the list of names from the link', async () => {
    await renderResigned();

    (row(3).querySelector('.complianceWorkerPropertiesLink') as HTMLElement).click();
    await settle();
    const items = Array.from(document.querySelectorAll('.cdk-overlay-container .complianceWorkerPropertiesItem'));
    expect(items.map(i => text(i))).toEqual(['Hedegård', 'Mosegård', 'Skovly']);
  });

  it('keeps Ejendomme right after Grupper, as on Aktive', async () => {
    await renderResigned();

    const headers = Array.from(fixture.nativeElement.querySelectorAll('#complianceWorkersTable thead th') as NodeListOf<Element>)
      .map(th => text(th));
    expect(headers.indexOf('Ejendomme')).toBe(headers.indexOf('Grupper') + 1);
  });
});
