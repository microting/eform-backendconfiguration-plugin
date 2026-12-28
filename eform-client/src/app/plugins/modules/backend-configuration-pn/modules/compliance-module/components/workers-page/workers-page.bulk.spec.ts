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
import {WorkerListModel, WorkerListRow} from '../../models/compliance-workers.models';
import {CompliancePropertiesService} from '../../services/compliance-properties.service';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceWorkerBulkAssignDialogComponent} from './bulk-assign/bulk-assign-dialog.component';
import {ComplianceWorkersPageComponent} from './workers-page.component';

const ACTIVE: WorkerListRow = {
  siteId: 42, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '1021', roleId: 2,
  roleName: 'Medarbejder', phone: '12345678', email: '', timeRegistrationEnabled: true,
  tags: [{id: 7, name: 'Stald'}, {id: 8, name: 'Mark'}, {id: 9, name: 'Kontor'}],
  properties: [{id: 3, name: 'Hedegård', city: 'Grindsted'}, {id: 4, name: 'Bakkegård', city: 'Grindsted'},
    {id: 5, name: 'Skovly', city: 'Vejen'}],
  functionsOn: 4, functionsTotal: 6, languageCode: 'da', hireDate: '2026-03-15', hireDateMissing: false,
  referencePeriodMonths: 4,
};
const LEGACY: WorkerListRow = {
  ...ACTIVE, siteId: 43, firstName: 'Ivan', lastName: 'Petrenko', initials: null, employeeNo: '', roleId: null,
  roleName: null, tags: [], properties: [{id: 3, name: 'Hedegård', city: null}], languageCode: 'uk-UA',
  hireDate: null, hireDateMissing: true, referencePeriodMonths: null,
};
const RESIGNED: WorkerListRow = {
  ...ACTIVE, siteId: 44, firstName: 'Lars', lastName: 'Bjerg', initials: 'LBJ', tags: [], resignedAt: '2026-11-30',
  resignReason: 3, resignReasonText: null,
};

/** R13: choosing workers on Aktive and the bulk bar's "Tildel ejendom / gruppe / sprog". */
describe('ComplianceWorkersPageComponent bulk', () => {
  let fixture: ComponentFixture<ComplianceWorkersPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let dialog: {open: ReturnType<typeof vi.fn>};
  let dialogResults: unknown[];

  function listModel(tab: string): WorkerListModel {
    return {rows: structuredClone(tab === 'resigned' ? [RESIGNED] : [ACTIVE, LEGACY]), activeCount: 2, resignedCount: 1};
  }

  beforeEach(() => {
    dialogResults = [];
    service = {
      list: vi.fn((request: {tab: string}) => of({success: true, message: '', model: listModel(request.tab)})),
      roles: vi.fn(() => of({success: true, message: '', model: [
        {id: 2, key: 'employee', name: 'Medarbejder', sortOrder: 2, isLeader: false},
        {id: 1, key: 'leader', name: 'Leder', sortOrder: 1, isLeader: true},
      ]})),
    };
    dialog = {open: vi.fn(() => ({afterClosed: () => of(dialogResults.shift())}))};
    TestBed.configureTestingModule({
      imports: [ComplianceWorkersPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceWorkersService, useValue: service},
        {provide: BackendConfigurationPnPropertiesService, useValue: {
          getAllPropertiesDictionary: vi.fn(() => of({success: true, message: '', model: [{id: 3, name: 'Hedegård'}]})),
        }},
        // P2: the towns of the property picker.
        {provide: CompliancePropertiesService, useValue: {list: vi.fn(() => of({success: false, message: ''}))}},
        {provide: ComplianceWorkerGroupsService, useValue: {
          ensureMiljoeteam: vi.fn(() => of({success: true, message: '', model: {
            state: 'ok', tagId: 1, name: 'Miljøteam', propertyCount: 1, without: [],
          }})),
          list: vi.fn(() => of({success: true, message: '', model: {groups: [{
            tagId: 7, name: 'Stald', description: null, kind: 'normal', locked: false, members: [], openTasks: [],
          }]}})),
        }},
        {provide: AppSettingsStateService, useValue: {
          getLanguages: vi.fn(() => of({success: true, message: '', model: {languages: [
            {id: 1, name: 'Danish', languageCode: 'da', isActive: true},
            {id: 2, name: 'English', languageCode: 'en-US', isActive: false},
          ]}})),
        }},
        {provide: MatDialog, useValue: dialog},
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
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  async function click(selector: string): Promise<void> {
    q<HTMLElement>(selector)!.click();
    await settle();
  }

  it('the bar asks for a choice, with Tildel disabled, until a worker is chosen', async () => {
    await render();

    expect(text('#complianceWorkersBulkText')).toBe('Vælg medarbejdere for at tildele ejendom, gruppe eller sprog');
    expect(q<HTMLButtonElement>('#complianceWorkersBulkProperties')!.disabled).toBe(true);
    expect(q('#complianceWorkersBulkClear')).toBeNull();

    await click('#complianceWorkerSelect-1');

    expect(text('#complianceWorkersBulkText')).toBe('1 valgt');
    expect(text('#complianceWorkersBulkProperties')).toBe('Tildel ejendom');
    expect(text('#complianceWorkersBulkGroups')).toBe('Tildel gruppe');
    expect(text('#complianceWorkersBulkLanguage')).toBe('Tildel sprog');
    expect(q<HTMLButtonElement>('#complianceWorkersBulkGroups')!.disabled).toBe(false);
    expect(text('#complianceWorkersBulkClear')).toBe('Ryd valg');
  });

  it('the header box chooses every row shown, and again clears them', async () => {
    await render();

    await click('#complianceWorkersSelectAll');
    expect(text('#complianceWorkersBulkText')).toBe('2 valgt');
    expect(q<HTMLInputElement>('#complianceWorkerSelect-0')!.checked).toBe(true);

    await click('#complianceWorkersSelectAll');
    expect(q('#complianceWorkersBulkClear')).toBeNull();
  });

  it('Ophørte has no bar and no boxes; back on Aktive nothing is chosen', async () => {
    await render();
    await click('#complianceWorkerSelect-0');
    await click('#complianceWorkersTab-resigned');

    expect(q('#complianceWorkersBulkBar')).toBeNull();
    expect(q('.complianceWorkerSelect')).toBeNull();
    await click('#complianceWorkersTab-active');
    expect(text('#complianceWorkersBulkText')).toBe('Vælg medarbejdere for at tildele ejendom, gruppe eller sprog');
  });

  it('Tildel opens the dialog with the chosen rows, then shows its text and failures and reloads', async () => {
    await render();
    dialogResults.push({
      message: '1 medarbejdere er nu også i Stald.',
      failures: [{siteId: 43, name: 'Ivan Petrenko', success: false, message: 'Ikke gemt'}],
    });
    await click('#complianceWorkerSelect-0');
    await click('#complianceWorkerSelect-1');
    await click('#complianceWorkersBulkGroups');

    const [component, config] = dialog.open.mock.calls[0];
    expect(component).toBe(ComplianceWorkerBulkAssignDialogComponent);
    expect(config.data.kind).toBe('groups');
    expect(config.data.rows.map((r: WorkerListRow) => r.siteId)).toEqual([42, 43]);
    expect(config.data.tags).toEqual([{id: 7, name: 'Stald'}]);
    expect(text('#complianceWorkersMessage')).toBe('1 medarbejdere er nu også i Stald.');
    expect(text('#complianceWorkersBulkFailures b')).toBe('Kunne ikke ændres:');
    expect(text('#complianceWorkersBulkFailures li')).toBe('Ivan Petrenko: Ikke gemt');
    expect(text('#complianceWorkersBulkText')).toBe('Vælg medarbejdere for at tildele ejendom, gruppe eller sprog');
    expect(service.list).toHaveBeenCalledTimes(2);
  });

  it('a cancelled dialog keeps the choice and reloads nothing', async () => {
    await render();
    dialogResults.push(undefined);
    await click('#complianceWorkerSelect-0');
    await click('#complianceWorkersBulkLanguage');

    expect(dialog.open.mock.calls[0][1].data.kind).toBe('language');
    expect(text('#complianceWorkersBulkText')).toBe('1 valgt');
    expect(service.list).toHaveBeenCalledTimes(1);
  });
});
