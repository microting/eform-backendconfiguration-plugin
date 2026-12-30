import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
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

const ROW: WorkerListRow = {
  siteId: 42, firstName: 'Olena', lastName: 'Kovalenko', initials: 'OKO', employeeNo: '1003', roleId: 2,
  roleName: 'Medarbejder', phone: '+45 52 10 20 30', email: '', timeRegistrationEnabled: false, tags: [],
  properties: [{id: 3, name: 'Test C-sharp', city: null}], functionsOn: 1, functionsTotal: 6, languageCode: 'uk-UA',
  hireDate: '2026-12-01', hireDateMissing: false, referencePeriodMonths: 4,
};

/** P2: the Sprog filter, Nulstil, the language as name and code chip, and no Opsætning button. */
describe('ComplianceWorkersPageComponent (P2)', () => {
  let fixture: ComponentFixture<ComplianceWorkersPageComponent>;
  let list: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    list = vi.fn(() => of({success: true, message: '', model: {rows: [structuredClone(ROW)], activeCount: 1, resignedCount: 0}}));
    TestBed.configureTestingModule({
      imports: [ComplianceWorkersPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceWorkersService, useValue: {list, roles: vi.fn(() => of({success: true, message: '', model: []}))}},
        {provide: BackendConfigurationPnPropertiesService, useValue: {
          getAllPropertiesDictionary: vi.fn(() => of({success: true, message: '', model: [{id: 3, name: 'Test C-sharp'}]})),
        }},
        {provide: CompliancePropertiesService, useValue: {
          list: vi.fn(() => of({success: true, message: '', model: {total: 1, zipCodes: [], items: [
            {id: 3, name: 'Test C-sharp', city: 'Bramming'},
          ]}})),
        }},
        {provide: ComplianceWorkerGroupsService, useValue: {
          ensureMiljoeteam: vi.fn(() => of({success: true, message: '', model: null})),
          list: vi.fn(() => of({success: true, message: '', model: {groups: []}})),
        }},
        {provide: AppSettingsStateService, useValue: {
          getLanguages: vi.fn(() => of({success: true, message: '', model: {languages: [
            {id: 1, name: 'Danish', languageCode: 'da', isActive: true},
            {id: 3, name: 'Deutsch', languageCode: 'de-DE', isActive: true},
            {id: 4, name: 'українська', languageCode: 'uk-UA', isActive: false},
          ]}})),
        }},
        {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: Router, useValue: {navigate: vi.fn()}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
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

  it('shows the language as its code, not the raw "uk-UA", with the name for screen readers (inactive languages too)', async () => {
    await render();

    // René, 30.12.2026: only the code is visible ("UK"), not "Ukrainsk UK".
    expect(text('.complianceWorkerLanguageCode')).toBe('UK');
    expect(q('.complianceWorkerLanguageCode')!.classList).toContain('compliance-code');
    expect(text('.complianceWorkerLanguageName')).toBe('Ukrainsk');
  });

  it('the header has Grupper, Importér and Opret, and no Opsætning (it is in the menu)', async () => {
    await render();

    expect(q('#complianceWorkersSetupLink')).toBeNull();
    expect(q('#complianceWorkersGroupsLink')).not.toBeNull();
    expect(q('#complianceWorkersImport')).not.toBeNull();
    expect(q('#complianceWorkersCreate')).not.toBeNull();
  });

  it('the filters carry their name inside ("Rolle: alle"), and Sprog lists da/en/uk then the other active ones', async () => {
    await render();

    const first = (id: string) => q<HTMLSelectElement>(id)!.options[0].textContent!.trim();
    expect([first('#complianceWorkersRole'), first('#complianceWorkersGroup'), first('#complianceWorkersProperty'),
      first('#complianceWorkersLanguage')]).toEqual(['Rolle: alle', 'Gruppe: alle', 'Ejendom: alle', 'Sprog: alle']);
    expect(Array.from(q<HTMLSelectElement>('#complianceWorkersLanguage')!.options).map(o => o.textContent!.trim()))
      .toEqual(['Sprog: alle', 'Dansk', 'Engelsk', 'Ukrainsk', 'Deutsch']);
    expect(fixture.nativeElement.querySelectorAll('#complianceWorkersFilters label')).toHaveLength(0);
  });

  it('Sprog filters on the server; Nulstil is off without a filter and clears Sprog', async () => {
    await render();
    const reset = () => q<HTMLButtonElement>('#complianceWorkersReset')!;
    expect(reset().disabled).toBe(true);

    const language = q<HTMLSelectElement>('#complianceWorkersLanguage')!;
    language.selectedIndex = 3;
    language.dispatchEvent(new Event('change'));
    await settle();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({languageCode: 'uk-UA'}));
    expect(reset().disabled).toBe(false);

    reset().click();
    await settle();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({languageCode: null}));
    expect(reset().disabled).toBe(true);
  });

  it('passes the dialog the three app languages, and the properties with their town from the overview',
    async () => {
      await render();
      const dialog = TestBed.inject(MatDialog) as unknown as {open: ReturnType<typeof vi.fn>};
      dialog.open.mockReturnValue({afterClosed: () => of(undefined)});

      q<HTMLButtonElement>('#complianceWorkersCreate')!.click();
      const data = dialog.open.mock.calls.at(-1)![1].data;
      expect(data.languages.map((l: {languageCode: string}) => l.languageCode)).toEqual(['da', 'en-US', 'uk-UA', 'de-DE']);
      expect(data.properties).toEqual([{id: 3, name: 'Test C-sharp', city: 'Bramming'}]);
    });
});
