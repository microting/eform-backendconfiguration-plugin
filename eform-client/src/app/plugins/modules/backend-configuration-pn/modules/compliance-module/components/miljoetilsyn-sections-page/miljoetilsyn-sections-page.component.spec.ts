import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {MiljoetilsynSectionsModel} from '../../models/compliance-miljoetilsyn.models';
import {ComplianceMiljoetilsynService} from '../../services/compliance-miljoetilsyn.service';
import {MILJOETILSYN_SETUP_URL} from '../miljoetilsyn-page/miljoetilsyn-page.component';
import {MILJOETILSYN_TEMPLATES_URL} from '../miljoetilsyn-steps/miljoetilsyn-steps.component';
import {ComplianceMiljoetilsynSectionsPageComponent} from './miljoetilsyn-sections-page.component';

const SECTIONS: MiljoetilsynSectionsModel = {
  sectionElements: [{setTemplateId: 21, name: 'Gylleudslusning'}],
  properties: [{
    propertyId: 5,
    name: 'Lerhøjgaard I/S',
    stables: [{id: 40, name: 'Farestald'}],
    sections: [
      {id: 41, name: 'Farestald afsnit 1', stableName: 'Farestald', isOn: true, hasHadControl: false},
      {id: 42, name: 'Farestald afsnit 2', stableName: 'Farestald', isOn: false, hasHadControl: true},
    ],
  }],
  without: [],
};

describe('ComplianceMiljoetilsynSectionsPageComponent', () => {
  let fixture: ComponentFixture<ComplianceMiljoetilsynSectionsPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let router: {navigate: ReturnType<typeof vi.fn>};
  let propertyIds: string | null;

  const ok = (model?: unknown) => of({success: true, message: '', model});

  beforeEach(() => {
    propertyIds = '5';
    service = {
      sections: vi.fn(() => ok(structuredClone(SECTIONS))),
      createSections: vi.fn(() => ok([43, 44])),
      saveSections: vi.fn(() => ok()),
      deleteSection: vi.fn(() => ok()),
    };
    router = {navigate: vi.fn(() => Promise.resolve(true))};
    TestBed.configureTestingModule({
      imports: [ComplianceMiljoetilsynSectionsPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceMiljoetilsynService, useValue: service},
        {provide: Router, useValue: router},
        {provide: ActivatedRoute, useValue: {snapshot: {get queryParamMap() { return convertToParamMap(propertyIds ? {propertyIds} : {}); }}}},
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
    fixture = TestBed.createComponent(ComplianceMiljoetilsynSectionsPageComponent);
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const all = (selector: string): HTMLElement[] => Array.from(fixture.nativeElement.querySelectorAll(selector));
  const text = (el: Element | null) => el?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  function type(input: HTMLInputElement, value: string): void {
    input.value = value;
    input.dispatchEvent(new Event('input'));
  }

  it('shows step 2 with step 1 done, the lead, "Opret flere" and the sections with their ticks', async () => {
    await render();

    expect(service.sections).toHaveBeenCalledWith([5]);
    expect(text(q('#complianceMiljoetilsynSetupTitle'))).toBe('Miljøtilsyn · Lerhøjgaard I/S');
    expect(q('#complianceMiljoetilsynStep1')!.classList).toContain('complianceMiljoetilsynStepDone');
    expect(q('#complianceMiljoetilsynStep2')!.getAttribute('aria-current')).toBe('step');
    expect(q<HTMLButtonElement>('#complianceMiljoetilsynStep3')!.disabled).toBe(true);
    expect(text(q('#complianceMiljoetilsynSectionsLead'))).toBe(
      'Staldafsnit med gylleudslusning får kontrollen af udslusningen. Opret mange på én gang.');
    expect(all('#complianceMiljoetilsynSectionTable-5 th').map(text).slice(0, 3)).toEqual(['Staldafsnit', 'Stald', 'Gylleudslusning']);
    expect(all('.complianceMiljoetilsynSection').map(r => Array.from(r.querySelectorAll('td')).slice(0, 2).map(text)))
      .toEqual([['Farestald afsnit 1', 'Farestald'], ['Farestald afsnit 2', 'Farestald']]);
    expect(all('.complianceMiljoetilsynSectionTick').map(x => (x as HTMLInputElement).checked)).toEqual([true, false]);
  });

  it('"Opret" makes the sections at once and keeps the ticks not yet saved', async () => {
    await render();
    (all('.complianceMiljoetilsynSectionTick')[1] as HTMLInputElement).click();
    type(q<HTMLInputElement>('.complianceMiljoetilsynSectionCount')!, '2');
    type(q<HTMLInputElement>('.complianceMiljoetilsynSectionName')!, ' Farestald afsnit ');
    await settle();
    const stable = q<HTMLSelectElement>('.complianceMiljoetilsynSectionStable')!;
    stable.value = stable.options[1].value;
    stable.dispatchEvent(new Event('change'));
    await settle();
    q<HTMLButtonElement>('.complianceMiljoetilsynCreateSectionsBtn')!.click();
    await settle();

    expect(service.createSections).toHaveBeenCalledWith(5, {count: 2, name: 'Farestald afsnit', stableId: 40, isOn: true});
    expect(service.sections).toHaveBeenCalledTimes(2);
    expect(all('.complianceMiljoetilsynSectionTick').map(x => (x as HTMLInputElement).checked)).toEqual([true, true]);
  });

  it('× removes the section and reloads', async () => {
    await render();
    q<HTMLButtonElement>('.complianceMiljoetilsynSection[data-section-id="42"] .complianceMiljoetilsynSectionDelete')!.click();
    await settle();

    expect(service.deleteSection).toHaveBeenCalledWith(42);
    expect(service.sections).toHaveBeenCalledTimes(2);
  });

  it('"Næste: Tjeklister" saves the ticked sections, then opens step 3; "Tilbage" opens step 1', async () => {
    await render();
    (all('.complianceMiljoetilsynSectionTick')[0] as HTMLInputElement).click();
    (all('.complianceMiljoetilsynSectionTick')[1] as HTMLInputElement).click();
    q<HTMLButtonElement>('#complianceMiljoetilsynSectionsNext')!.click();
    await settle();

    expect(service.saveSections).toHaveBeenCalledWith({properties: [{propertyId: 5, sectionIds: [42]}]});
    expect(router.navigate).toHaveBeenCalledWith([MILJOETILSYN_TEMPLATES_URL], {queryParams: {propertyIds: '5'}});

    q<HTMLButtonElement>('#complianceMiljoetilsynSectionsBack')!.click();
    expect(router.navigate).toHaveBeenCalledWith([MILJOETILSYN_SETUP_URL], {queryParams: {propertyIds: '5'}});
  });

  it('names the properties without the task, and says so when the set has none', async () => {
    const model = structuredClone(SECTIONS);
    model.without = ['Bedriften I/S'];
    service.sections.mockReturnValue(ok(model));
    propertyIds = '5,6';
    await render();
    expect(text(q('#complianceMiljoetilsynSetupTitle'))).toBe('Miljøtilsyn · 2 ejendomme');
    expect(text(q('#complianceMiljoetilsynSectionsWithout'))).toBe('Har ikke Gylleudslusning og er ikke med her: Bedriften I/S');

    fixture.destroy();
    service.sections.mockReturnValue(ok({sectionElements: [], properties: [], without: ['Lerhøjgaard I/S']}));
    propertyIds = '5';
    await render();
    expect(text(q('#complianceMiljoetilsynNoSectionTask'))).toBe('Miljøtilsyn har endnu ingen opgave pr. staldafsnit');
    expect(q<HTMLButtonElement>('#complianceMiljoetilsynSectionsNext')!.disabled).toBe(false);
  });

  it('keeps the page and shows the reason on a refused save', async () => {
    service.saveSections.mockReturnValue(of({success: false, message: 'Staldafsnittet findes ikke'}));
    await render();
    q<HTMLButtonElement>('#complianceMiljoetilsynSectionsNext')!.click();
    await settle();

    expect(text(q('#complianceMiljoetilsynSectionsError'))).toBe('Staldafsnittet findes ikke');
    expect(router.navigate).not.toHaveBeenCalled();
  });
});
