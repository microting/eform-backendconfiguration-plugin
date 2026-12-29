import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {ToastrService} from 'ngx-toastr';
import {of} from 'rxjs';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {WorkerListRow, workerLanguageOptions} from '../../../models/compliance-workers.models';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {ComplianceWorkerDialogComponent, WorkerDialogData} from './worker-dialog.component';
import {WORKER_DIALOG_DATE_PROVIDERS} from './worker-dialog.testing';

const ROLES = [
  {id: 1, key: 'leader', name: 'Leder', sortOrder: 1, isLeader: true},
  {id: 2, key: 'employee', name: 'Medarbejder', sortOrder: 2, isLeader: false},
];
const PROPERTIES = [
  {id: 3, name: 'Lerhøjgaard I/S', city: 'Bramming'},
  {id: 4, name: 'abc', city: null},
  {id: 5, name: 'Bedriften I/S', city: null},
  {id: 6, name: 'Engly', city: 'Bramming'},
];

/** P2: Opret medarbejder as in Skallen: da/en/uk, Medarbejder, the property picker by town, 48 t as radios. */
describe('ComplianceWorkerDialogComponent (P2)', () => {
  let fixture: ComponentFixture<ComplianceWorkerDialogComponent>;
  let service: {create: ReturnType<typeof vi.fn>; update: ReturnType<typeof vi.fn>};

  async function render(worker: WorkerListRow | null): Promise<void> {
    service = {
      create: vi.fn(() => of({success: true, message: '', model: {siteId: 50, initials: 'OKO', warnings: []}})),
      update: vi.fn(() => of({success: true, message: '', model: {siteId: 42, initials: 'MLU', warnings: []}})),
    };
    const data: WorkerDialogData = {
      row: worker, roles: ROLES, tags: [{id: 7, name: 'Miljøteam'}] as any, properties: PROPERTIES,
      languages: workerLanguageOptions([], worker?.languageCode),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerDialogComponent, TranslateModule.forRoot()],
      providers: [
        ...WORKER_DIALOG_DATE_PROVIDERS,
        {provide: MatDialogRef, useValue: {close: vi.fn()}},
        {provide: MAT_DIALOG_DATA, useValue: data},
        {provide: ComplianceWorkersService, useValue: service},
        {provide: ToastrService, useValue: {warning: vi.fn()}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceWorkerDialogComponent);
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const options = (selector: string) =>
    Array.from(q<HTMLSelectElement>(selector)!.options).map(o => o.textContent!.trim());

  async function input(selector: string, value: string): Promise<void> {
    const el = q<HTMLInputElement>(selector)!;
    el.value = value;
    el.dispatchEvent(new Event('input'));
    await settle();
  }

  async function click(selector: string): Promise<void> {
    q<HTMLElement>(selector)!.click();
    await settle();
  }

  it('Opret offers Dansk (da), Engelsk (en) and Ukrainsk (uk), starts at Dansk and Medarbejder, without "—"', async () => {
    await render(null);

    expect(options('#complianceWorkerLanguage')).toEqual(['Dansk (da)', 'Engelsk (en)', 'Ukrainsk (uk)']);
    expect(q<HTMLSelectElement>('#complianceWorkerLanguage')!.value).toBe('da');
    expect(text('#complianceWorkerLanguageNote')).toBe('Sprog: Dansk (da) · Engelsk (en) · Ukrainsk (uk)');
    expect(options('#complianceWorkerRole')).toEqual(['Leder', 'Medarbejder']);
    expect(fixture.componentInstance.roleId).toBe(2);
  });

  it('48 t is two radios, 4 måneder checked for Opret; 12 måneder is saved when chosen', async () => {
    await render(null);

    const radios = Array.from(fixture.nativeElement.querySelectorAll('#complianceWorkerPeriod input[type="radio"]')) as
      HTMLInputElement[];
    expect(radios.map(r => r.id)).toEqual(['complianceWorkerPeriod-4', 'complianceWorkerPeriod-12']);
    expect(radios.map(r => r.checked)).toEqual([true, false]);
    expect(text('#complianceWorkerPeriod')).toContain('4 måneder');
    expect(text('#complianceWorkerPeriod')).toContain('12 måneder');

    await click('#complianceWorkerPeriod-12');
    expect(fixture.componentInstance.model.referencePeriodMonths).toBe(12);
  });

  it('Ukrainsk is saved as the SDK code uk-UA', async () => {
    await render(null);
    const language = q<HTMLSelectElement>('#complianceWorkerLanguage')!;
    language.value = 'uk-UA';
    language.dispatchEvent(new Event('change'));
    await settle();

    expect(fixture.componentInstance.model.languageCode).toBe('uk-UA');
  });

  it('groups the properties by town, "Uden by" last, and the search narrows them', async () => {
    await render(null);

    const towns = () => Array.from(fixture.nativeElement.querySelectorAll('.complianceWorkerPropertyTown'))
      .map((g: any) => g.querySelector('b').textContent.trim());
    expect(towns()).toEqual(['Bramming', 'Uden by']);

    await input('#complianceWorkerPropertySearch', 'bedrift');
    expect(towns()).toEqual(['Uden by']);
    expect(q('#complianceWorkerProperty-5')).not.toBeNull();
    expect(q('#complianceWorkerProperty-3')).toBeNull();

    await input('#complianceWorkerPropertySearch', 'zzz');
    expect(text('#complianceWorkerPropertyNoMatch')).toBe('Ingen match.');
    expect(q<HTMLButtonElement>('#complianceWorkerPropertySelectShown')!.disabled).toBe(true);
  });

  it('"Vælg alle viste" gives access to every property the search shows, and keeps earlier choices', async () => {
    await render(null);
    await click('#complianceWorkerProperty-4');

    await input('#complianceWorkerPropertySearch', 'Bramming');
    expect(text('#complianceWorkerPropertySelectShown')).toBe('Vælg alle viste');
    await click('#complianceWorkerPropertySelectShown');

    expect(fixture.componentInstance.model.propertyIds).toEqual([3, 4, 6]);
  });

  it('Redigér keeps a stored period and a language outside the three, and still offers "—" for the role', async () => {
    await render({
      siteId: 42, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '', roleId: null, roleName: null,
      phone: '', email: '', timeRegistrationEnabled: false, tags: [], properties: [PROPERTIES[0]], functionsOn: 0,
      functionsTotal: 6, languageCode: 'de-DE', hireDate: null, hireDateMissing: true, referencePeriodMonths: null,
    });

    expect(options('#complianceWorkerRole')[0]).toBe('—');
    expect(q<HTMLSelectElement>('#complianceWorkerLanguage')!.value).toBe('de-DE');
    expect((fixture.nativeElement.querySelectorAll('#complianceWorkerPeriod input:checked') as NodeList).length,
      'no period stored: none checked').toBe(0);
    expect(fixture.componentInstance.model.referencePeriodMonths).toBeNull();
  });
});
