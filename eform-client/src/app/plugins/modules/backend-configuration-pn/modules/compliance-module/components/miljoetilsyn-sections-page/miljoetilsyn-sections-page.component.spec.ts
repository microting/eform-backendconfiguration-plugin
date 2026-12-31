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

  it('shows step 2 with step 1 done, the lead, Skallen\'s bulk tool and the sections as chips', async () => {
    await render();

    expect(service.sections).toHaveBeenCalledWith([5]);
    expect(text(q('#complianceMiljoetilsynSetupTitle'))).toBe('Miljøtilsyn · Lerhøjgaard I/S');
    expect(q('#complianceMiljoetilsynStep1')!.classList).toContain('complianceMiljoetilsynStepDone');
    expect(q('#complianceMiljoetilsynStep2')!.getAttribute('aria-current')).toBe('step');
    expect(q<HTMLButtonElement>('#complianceMiljoetilsynStep3')!.disabled).toBe(true);
    expect(text(q('#complianceMiljoetilsynSectionsLead'))).toBe(
      'Staldafsnit med gylleudslusning får kontrollen af udslusningen. Opret mange på én gang.');
    expect(text(q('#complianceMiljoetilsynSectionsCount'))).toBe('1 af de valgte ejendomme har Gylleudslusning.');
    expect(text(q('#complianceMiljoetilsynBulkTitle'))).toBe('Opret mange med fortløbende numre på 1 markeret ejendom');
    expect(q<HTMLInputElement>('#complianceMiljoetilsynBulkName')!.value).toBe('Alle sektioner');
    expect(text(q('#complianceMiljoetilsynBulkCreateLabel'))).toBe('Opret 1 på 1');
    expect(text(q('#complianceMiljoetilsynBulkPreview')))
      .toBe('Bliver til: Alle sektioner. Fra og Til er tomme, så navnet sættes på hver ejendom. Navne, der findes i forvejen, springes over.');
    expect(all('.complianceMiljoetilsynQuick').map(text)).toEqual(['Klima 1–10', 'Slagte 1–12', 'Fare 1–6', 'Løbe 1–4', 'Smågrise 1–8']);
    expect(all('#complianceMiljoetilsynSectionTable th').map(text)).toEqual(['', 'Ejendom', 'Staldafsnit med gylleudslusning']);
    expect(all('.complianceMiljoetilsynSectionTick').map(text)).toEqual(['Farestald › Farestald afsnit 1', 'Farestald › Farestald afsnit 2']);
    expect(all('.complianceMiljoetilsynSectionTick').map(x => x.getAttribute('aria-pressed'))).toEqual(['true', 'false']);
    expect(text(q('.complianceMiljoetilsynSectionCount'))).toBe('2 staldafsnit');
  });

  it('a quick name fills Navn / Fra / Til; "Opret N på M" sends the numbered names to every marked property', async () => {
    const two = structuredClone(SECTIONS);
    two.properties.push({propertyId: 6, name: 'Bedriften I/S', stables: [], sections: []});
    service.sections.mockReturnValue(ok(two));
    propertyIds = '5,6';
    await render();

    q<HTMLButtonElement>('.complianceMiljoetilsynQuick')!.click();
    await settle();
    expect(q<HTMLInputElement>('#complianceMiljoetilsynBulkName')!.value).toBe('Klima');
    expect(q<HTMLInputElement>('#complianceMiljoetilsynBulkFrom')!.value).toBe('1');
    expect(q<HTMLInputElement>('#complianceMiljoetilsynBulkTo')!.value).toBe('10');
    expect(text(q('#complianceMiljoetilsynBulkCreateLabel'))).toBe('Opret 10 på 2');
    expect(text(q('#complianceMiljoetilsynBulkPreview'))).toBe('Bliver til: Klima 1, Klima 2 … Klima 10. Navne, der findes i forvejen, springes over.');

    // Only the marked properties get them.
    (q<HTMLInputElement>('.complianceMiljoetilsynSectionsProperty[data-property-id="6"] .complianceMiljoetilsynSectionsMark')!).click();
    await settle();
    expect(text(q('#complianceMiljoetilsynBulkCreateLabel'))).toBe('Opret 10 på 1');
    q<HTMLButtonElement>('#complianceMiljoetilsynBulkCreate')!.click();
    await settle();

    const names = Array.from({length: 10}, (_, i) => `Klima ${i + 1}`);
    expect(service.createSections).toHaveBeenCalledTimes(1);
    expect(service.createSections).toHaveBeenCalledWith(5, {count: 10, name: 'Klima 1', names, stableId: null, isOn: true});
    expect(service.sections).toHaveBeenCalledTimes(2);
  });

  it('"Slet alle oprettede" asks "Ja, slet N på M" first, then deletes every section of the marked properties', async () => {
    await render();
    q<HTMLButtonElement>('#complianceMiljoetilsynBulkDelete')!.click();
    await settle();
    expect(service.deleteSection).not.toHaveBeenCalled();
    expect(text(q('#complianceMiljoetilsynBulkDeleteYes'))).toContain('Ja, slet 2 på 1');

    q<HTMLButtonElement>('#complianceMiljoetilsynBulkDeleteYes')!.click();
    await settle();
    expect(service.deleteSection.mock.calls.map(c => c[0])).toEqual([41, 42]);
    expect(service.sections).toHaveBeenCalledTimes(2);
  });

  it('adds one section by its name, and "Slet alle" on a property deletes its sections', async () => {
    await render();
    type(q<HTMLInputElement>('.complianceMiljoetilsynSingleName')!, ' Sygesti ');
    await settle();
    q<HTMLButtonElement>('.complianceMiljoetilsynSingleAdd')!.click();
    await settle();
    expect(service.createSections).toHaveBeenCalledWith(5, {count: 1, name: 'Sygesti', names: ['Sygesti'], stableId: null, isOn: true});

    q<HTMLButtonElement>('.complianceMiljoetilsynDeleteAllOne')!.click();
    await settle();
    expect(service.deleteSection.mock.calls.map(c => c[0])).toEqual([41, 42]);
  });

  it('× removes the section and reloads', async () => {
    await render();
    q<HTMLButtonElement>('.complianceMiljoetilsynSection[data-section-id="42"] .complianceMiljoetilsynSectionDelete')!.click();
    await settle();

    expect(service.deleteSection).toHaveBeenCalledWith(42);
    expect(service.sections).toHaveBeenCalledTimes(2);
  });

  it('"Næste" saves the sections that are on, then opens step 3; "Tilbage" opens step 1', async () => {
    await render();
    (all('.complianceMiljoetilsynSectionTick')[0] as HTMLButtonElement).click();
    (all('.complianceMiljoetilsynSectionTick')[1] as HTMLButtonElement).click();
    await settle();
    // Section 41 is off now, 42 on: the property still has a section on, so no question is asked.
    q<HTMLButtonElement>('#complianceMiljoetilsynSectionsNext')!.click();
    await settle();

    expect(q('#complianceMiljoetilsynSectionsConfirmEmpty')).toBeNull();
    expect(service.saveSections).toHaveBeenCalledWith({properties: [{propertyId: 5, sectionIds: [42]}]});
    expect(router.navigate).toHaveBeenCalledWith([MILJOETILSYN_TEMPLATES_URL], {queryParams: {propertyIds: '5'}});

    q<HTMLButtonElement>('#complianceMiljoetilsynSectionsBack')!.click();
    expect(router.navigate).toHaveBeenCalledWith([MILJOETILSYN_SETUP_URL], {queryParams: {propertyIds: '5'}});
  });

  it('warns when a property has the task but no sections, and "Næste" asks before going on', async () => {
    const model = structuredClone(SECTIONS);
    model.properties.push({propertyId: 6, name: 'Bedriften I/S', stables: [], sections: []});
    service.sections.mockReturnValue(ok(model));
    propertyIds = '5,6';
    await render();

    expect(text(q('#complianceMiljoetilsynSectionsEmptyWarning')))
      .toBe('Gylleudslusning er valgt, men ingen staldafsnit – der oprettes ingen kontrol: Bedriften I/S');
    expect(text(q('.complianceMiljoetilsynSectionsProperty[data-property-id="6"] .complianceMiljoetilsynSectionsRowWarning')))
      .toContain('Ingen staldafsnit – ingen kontrol');
    expect(q('.complianceMiljoetilsynSectionsProperty[data-property-id="5"] .complianceMiljoetilsynSectionsRowWarning')).toBeNull();

    q<HTMLButtonElement>('#complianceMiljoetilsynSectionsNext')!.click();
    await settle();
    expect(service.saveSections).not.toHaveBeenCalled();
    expect(text(q('#complianceMiljoetilsynSectionsConfirmEmpty'))).toContain('Der oprettes ingen kontrol for: Bedriften I/S. Fortsæt alligevel?');

    q<HTMLButtonElement>('#complianceMiljoetilsynSectionsConfirmNo')!.click();
    await settle();
    expect(q('#complianceMiljoetilsynSectionsConfirmEmpty')).toBeNull();
    expect(router.navigate).not.toHaveBeenCalled();

    q<HTMLButtonElement>('#complianceMiljoetilsynSectionsNext')!.click();
    await settle();
    q<HTMLButtonElement>('#complianceMiljoetilsynSectionsConfirmYes')!.click();
    await settle();
    expect(service.saveSections).toHaveBeenCalledWith({properties: [
      {propertyId: 5, sectionIds: [41]}, {propertyId: 6, sectionIds: []}]});
    expect(router.navigate).toHaveBeenCalledWith([MILJOETILSYN_TEMPLATES_URL], {queryParams: {propertyIds: '5,6'}});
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
