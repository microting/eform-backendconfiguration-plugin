import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {MiljoetilsynPropertyRow} from '../../models/compliance-miljoetilsyn.models';
import {ComplianceMiljoetilsynService} from '../../services/compliance-miljoetilsyn.service';
import {
  ComplianceMiljoetilsynPageComponent,
  MILJOETILSYN_SETUP_URL,
  PROGRAM_URL,
  zipCodesOf,
} from './miljoetilsyn-page.component';

function row(id: number, name: string, extra: Partial<MiljoetilsynPropertyRow> = {}): MiljoetilsynPropertyRow {
  return {
    id, name, address: null, zipCode: null, city: null, chr: null, cvr: null, ownerName: null, controlPlanCount: 0,
    technologyCount: 0, tankCount: 0, stallSectionCount: 0, isSetUp: false, ...extra,
  };
}

const ROWS = [
  row(1, 'Bedriften I/S'),
  row(2, 'Lerhøjgaard I/S', {address: 'Terpagervej 3, Bramming', zipCode: '6740', city: 'Bramming', chr: '55123',
    controlPlanCount: 3, technologyCount: 1, tankCount: 2, isSetUp: true}),
  row(3, 'Lokation 1', {address: 'Adresse 1', zipCode: '6740', city: 'Bramming'}),
];

describe('ComplianceMiljoetilsynPageComponent', () => {
  let fixture: ComponentFixture<ComplianceMiljoetilsynPageComponent>;
  let service: {properties: ReturnType<typeof vi.fn>};
  let router: {navigate: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    service = {properties: vi.fn(() => of({success: true, message: '', model: {setPublished: true, items: structuredClone(ROWS)}}))};
    router = {navigate: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceMiljoetilsynPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceMiljoetilsynService, useValue: service},
        {provide: Router, useValue: router},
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
    fixture = TestBed.createComponent(ComplianceMiljoetilsynPageComponent);
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const cells = () => Array.from(fixture.nativeElement.querySelectorAll('#complianceMiljoetilsynTable tbody tr'))
    .map((tr: any) => Array.from(tr.querySelectorAll('td')).slice(1)
      .map((td: any) => Array.from(td.childNodes).map((n: any) => n.textContent.trim()).filter(x => x).join(' ')));

  function select(id: string, index: number): void {
    const element = q<HTMLSelectElement>(id)!;
    element.selectedIndex = index;
    element.dispatchEvent(new Event('change'));
  }

  it('shows the title, the lead and one row per property with its counts and status', async () => {
    await render();

    expect(text('#complianceMiljoetilsynTitle')).toBe('Miljøtilsyn');
    expect(text('#complianceMiljoetilsynBack span')).toBe('Program');
    expect(text('#complianceMiljoetilsynShownCount')).toBe('Viser 3 af 3 ejendomme');
    expect(text('#complianceMiljoetilsynSelectedCount')).toBe('Vælg ejendomme for at opsætte dem');
    // The lead is bound through [innerHTML] for its bold words; the test DOM's sanitizer leaves it empty, so its text
    // is read from the translation.
    expect(q('#complianceMiljoetilsynLead')).not.toBeNull();
    expect(TestBed.inject(TranslateService).instant('Compliance miljoetilsyn: List lead'))
      .toContain('Trin 1 er <b>Kontrolplan</b>, <b>Miljøteknologi</b> og <b>Gyllebeholdere</b>');
    expect(TestBed.inject(TranslateService).instant('Compliance miljoetilsyn: List lead'))
      .toContain('Kontrollerne oprettes ud fra opsætningen.');
    const headers = Array.from(fixture.nativeElement.querySelectorAll('#complianceMiljoetilsynTable th'))
      .map((th: any) => th.textContent.trim()).filter(x => x);
    expect(headers).toEqual(['Ejendom', 'Kontrolplan', 'Miljøteknologi', 'Gyllebeholdere', 'Staldafsnit', 'Status']);
    expect(cells()).toEqual([
      ['Bedriften I/S –', '–', '–', '–', '–', 'Ikke opsat'],
      ['Lerhøjgaard I/S Terpagervej 3, Bramming', '3', '1', '2 tanke', '–', 'Opsat'],
      ['Lokation 1 Adresse 1', '–', '–', '–', '–', 'Ikke opsat'],
    ]);
    expect(q<HTMLButtonElement>('#complianceMiljoetilsynSetUpSelected')!.disabled).toBe(true);
    expect(q('#complianceMiljoetilsynNotPublished')).toBeNull();
  });

  it('filters by search, postcode and status in the page', async () => {
    await render();
    const search = q<HTMLInputElement>('#complianceMiljoetilsynSearch')!;
    search.value = '55123';
    search.dispatchEvent(new Event('input'));
    await settle();
    expect(cells().map(c => c[0])).toEqual(['Lerhøjgaard I/S Terpagervej 3, Bramming']);

    search.value = '';
    search.dispatchEvent(new Event('input'));
    select('#complianceMiljoetilsynZip', 1);
    await settle();
    expect(text('#complianceMiljoetilsynZip option')).toBe('Alle postnumre (3)');
    expect(cells().map(c => c[0])).toEqual(['Lerhøjgaard I/S Terpagervej 3, Bramming', 'Lokation 1 Adresse 1']);

    select('#complianceMiljoetilsynStatus', 1);
    await settle();
    expect(cells().map(c => c[0])).toEqual(['Lokation 1 Adresse 1']);
  });

  it('"Opsæt valgte" opens step 1 with the ticked properties in list order; "Vælg alle" ticks the shown ones', async () => {
    await render();
    q<HTMLInputElement>('#complianceMiljoetilsynSelect-3')!.click();
    q<HTMLInputElement>('#complianceMiljoetilsynSelect-1')!.click();
    await settle();
    expect(q<HTMLInputElement>('#complianceMiljoetilsynSelectAll')!.indeterminate).toBe(true);
    expect(text('#complianceMiljoetilsynSelectedCount')).toBe('2 valgt');
    expect(text('#complianceMiljoetilsynSetUpSelected')).toContain('Opsæt valgte (2)');
    q<HTMLButtonElement>('#complianceMiljoetilsynSetUpSelected')!.click();
    expect(router.navigate).toHaveBeenCalledWith([MILJOETILSYN_SETUP_URL], {queryParams: {propertyIds: '1,3'}});

    q<HTMLInputElement>('#complianceMiljoetilsynSelectAll')!.click();
    await settle();
    expect(fixture.componentInstance.selected.size).toBe(3);
    q<HTMLAnchorElement>('#complianceMiljoetilsynBack')!.click();
    expect(router.navigate).toHaveBeenCalledWith([PROGRAM_URL]);
  });

  it('says so and ticks nothing while Miljøtilsyn is not published', async () => {
    service.properties.mockReturnValue(of({success: true, message: '', model: {setPublished: false, items: structuredClone(ROWS)}}));
    await render();

    expect(text('#complianceMiljoetilsynNotPublished')).toContain('Miljøtilsyn er ikke udgivet');
    expect(q<HTMLInputElement>('#complianceMiljoetilsynSelect-1')!.disabled).toBe(true);
  });

  it('shows the reason when the list cannot be loaded', async () => {
    service.properties.mockReturnValue(of({success: false, message: 'Nej'}));
    await render();

    expect(text('#complianceMiljoetilsynError')).toBe('Nej');
  });

  it('zipCodesOf counts the properties per postcode, by postcode', () => {
    expect(zipCodesOf([row(1, 'a', {zipCode: '7100'}), row(2, 'b', {zipCode: '6740', city: 'Bramming'}),
      row(3, 'c', {zipCode: '6740 '}), row(4, 'd')]))
      .toEqual([{zip: '6740', city: 'Bramming', count: 2}, {zip: '7100', city: null, count: 1}]);
  });
});
