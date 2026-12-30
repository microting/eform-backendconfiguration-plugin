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
  properties: [{id: 3, name: 'Test C-sharp', city: 'Bramming'}, {id: 4, name: 'Vejen 1', city: 'Vejen'}],
  functionsOn: 2, functionsTotal: 6, functions: ['compliance', 'adhoc'], languageCode: 'uk-UA',
  hireDate: '2026-12-01', hireDateMissing: false, referencePeriodMonths: 4,
};

/**
 * The Skallen look of Medarbejdere › Oversigt: the classes the workspace theme styles (sentence-case headers, the blue
 * tick, the bordered language code, the Funktioner icons over their text, the Ejendomme select chip and the bulk bar).
 * The look itself is checked in the browser by the zp spec compliance-medarbejdere-skallen-stil.spec.ts.
 */
describe('ComplianceWorkersPageComponent, the Skallen look', () => {
  let fixture: ComponentFixture<ComplianceWorkersPageComponent>;

  beforeEach(() => {
    const list = vi.fn(() => of({success: true, message: '', model: {
      rows: [structuredClone(ROW)], activeCount: 1, resignedCount: 0,
    }}));
    TestBed.configureTestingModule({
      imports: [ComplianceWorkersPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceWorkersService, useValue: {list, roles: vi.fn(() => of({success: true, message: '', model: []}))}},
        {provide: BackendConfigurationPnPropertiesService, useValue: {
          getAllPropertiesDictionary: vi.fn(() => of({success: true, message: '', model: []})),
        }},
        {provide: CompliancePropertiesService, useValue: {
          list: vi.fn(() => of({success: true, message: '', model: {total: 0, zipCodes: [], items: []}})),
        }},
        {provide: ComplianceWorkerGroupsService, useValue: {
          ensureMiljoeteam: vi.fn(() => of({success: true, message: '', model: null})),
          list: vi.fn(() => of({success: true, message: '', model: {groups: []}})),
        }},
        {provide: AppSettingsStateService, useValue: {
          getLanguages: vi.fn(() => of({success: true, message: '', model: {languages: [
            {id: 1, name: 'Danish', languageCode: 'da', isActive: true},
            {id: 4, name: 'українська', languageCode: 'uk-UA', isActive: true},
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
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (el: Element | null) => el?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  /** What a sighted user reads: the text without the screen-reader-only parts. */
  const visibleText = (el: Element): string => {
    const copy = el.cloneNode(true) as HTMLElement;
    copy.querySelectorAll('.cdk-visually-hidden').forEach(hidden => hidden.remove());
    return text(copy)!;
  };

  it('the table has the sentence-case header class and the blue ticks', async () => {
    await render();

    expect(q('#complianceWorkersTable')!.classList).toContain('compliance-table');
    expect(q('#complianceWorkersSelectAll')!.classList).toContain('compliance-tick');
    expect(q('#complianceWorkerSelect-0')!.classList).toContain('compliance-tick');
  });

  it('Sprog shows only the code, on the Aktive tab; the name is the tooltip and the screen-reader text', async () => {
    await render();

    const cell = q('.complianceWorkerLanguage')!;
    expect(visibleText(cell)).toBe('UK');
    const code = cell.querySelector('.complianceWorkerLanguageCode')!;
    expect(code.classList).toContain('compliance-code');
    expect(code.getAttribute('aria-hidden')).toBe('true');
    expect(text(cell.querySelector('.complianceWorkerLanguageName.cdk-visually-hidden'))).toBe('Ukrainsk');
  });

  it('Funktioner puts the icons on one line and "2 af 6" under them', async () => {
    await render();

    const cell = q('.complianceWorkerFunctions')!;
    const icons = cell.querySelector('.compliance-fn-icons')!;
    expect(icons.querySelectorAll('.complianceWorkerFunctionIcon').length).toBeGreaterThan(0);
    const fnText = cell.querySelector('.complianceWorkerFunctionsText')!;
    expect(fnText.classList).toContain('compliance-fn-text');
    expect(icons.contains(fnText)).toBe(false);
    expect(text(fnText)).toBe('2 af 6');
  });

  it('Ejendomme opens from a select-like chip with the town counts in bold', async () => {
    await render();

    const chip = q('.complianceWorkerPropertiesLink')!;
    expect(chip.classList).toContain('compliance-select-chip');
    expect(Array.from(chip.querySelectorAll('b')).map(b => text(b))).toEqual(['1', '1']);
    // The chevron is drawn by the theme (::after), so the cell's text stays "Bramming 1 · Vejen 1".
    expect(chip.querySelector('mat-icon')).toBeNull();
    expect(text(chip)).toBe('Bramming 1 · Vejen 1');
  });

  it('the bulk bar is dashed until a worker is selected, then active', async () => {
    await render();

    const bar = () => q('#complianceWorkersBulkBar')!;
    expect(bar().classList).toContain('compliance-bulk-bar');
    expect(bar().classList).not.toContain('compliance-bulk-bar--active');
    q<HTMLInputElement>('#complianceWorkerSelect-0')!.click();
    detectChanges(fixture);
    expect(bar().classList).toContain('compliance-bulk-bar--active');
  });
});
