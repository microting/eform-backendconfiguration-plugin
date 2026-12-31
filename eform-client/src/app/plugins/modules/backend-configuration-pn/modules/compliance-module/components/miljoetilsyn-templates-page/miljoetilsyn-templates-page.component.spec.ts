import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {MiljoetilsynTemplatesModel} from '../../models/compliance-miljoetilsyn.models';
import {ComplianceMiljoetilsynService} from '../../services/compliance-miljoetilsyn.service';
import {ComplianceRolloutsService} from '../../services/compliance-rollouts.service';
import {ApiBaseService} from 'src/app/common/services';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {MILJOETILSYN_SECTIONS_URL} from '../miljoetilsyn-steps/miljoetilsyn-steps.component';
import {ComplianceMiljoetilsynTemplatesPageComponent} from './miljoetilsyn-templates-page.component';

const TEMPLATES: MiljoetilsynTemplatesModel = {
  options: [{id: 1, name: 'Vandsystem'}, {id: 2, name: 'Gylleudslusning'}, {id: 3, name: 'Eget vandtjek'}],
  tasks: [
    {setTemplateId: 11, name: 'Vandsystem', ownTemplateId: 1, perSection: false, controlTemplateId: null, noTemplate: false},
    {setTemplateId: 21, name: 'Gylleudslusning', ownTemplateId: 2, perSection: true, controlTemplateId: null, noTemplate: false},
  ],
  properties: [{
    propertyId: 5,
    name: 'Lerhøjgaard I/S',
    choices: [
      {setTemplateId: 11, controlTemplateId: 3, noTemplate: false},
      {setTemplateId: 21, controlTemplateId: null, noTemplate: false},
    ],
    sectionCount: 4,
    tanks: [
      {id: 70, name: 'Gyllebeholder 1', isOpen: true, hasAlarm: false, templateName: 'Gyllebeholder: flydelag'},
      {id: 71, name: 'Gyllebeholder 2', isOpen: false, hasAlarm: true, templateName: null},
    ],
  }],
};

describe('ComplianceMiljoetilsynTemplatesPageComponent', () => {
  let fixture: ComponentFixture<ComplianceMiljoetilsynTemplatesPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let rollouts: Record<string, ReturnType<typeof vi.fn>>;
  let router: {navigate: ReturnType<typeof vi.fn>};

  const ok = (model?: unknown) => of({success: true, message: '', model});

  beforeEach(() => {
    service = {
      templates: vi.fn(() => ok(structuredClone(TEMPLATES))),
      saveTemplates: vi.fn(() => ok(9)),
    };
    rollouts = {startRun: vi.fn(() => of({success: false, message: 'Kontrollen er slettet'}))};
    router = {navigate: vi.fn(() => Promise.resolve(true))};
    TestBed.configureTestingModule({
      imports: [ComplianceMiljoetilsynTemplatesPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceMiljoetilsynService, useValue: service},
        {provide: Router, useValue: router},
        {provide: ActivatedRoute, useValue: {snapshot: {queryParamMap: convertToParamMap({propertyIds: '5'})}}},
      ],
    });
    // Replaces the page's own ComplianceRolloutsService provider.
    TestBed.overrideComponent(ComplianceMiljoetilsynTemplatesPageComponent, {
      set: {providers: [{provide: ComplianceRolloutsService, useValue: rollouts}]},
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
    fixture = TestBed.createComponent(ComplianceMiljoetilsynTemplatesPageComponent);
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
  const selected = (el: HTMLSelectElement) => text(el.options[el.selectedIndex]);

  function choose(select: HTMLSelectElement, label: string): void {
    const index = Array.from(select.options).findIndex(o => text(o) === label);
    expect(index).toBeGreaterThanOrEqual(0);
    select.value = select.options[index].value;
    select.dispatchEvent(new Event('change'));
  }

  it('shows a checklist per task with the own first, "Afviger" where the property differs, and the tanks fixed by type', async () => {
    await render();

    expect(service.templates).toHaveBeenCalledWith([5]);
    expect(text(q('#complianceMiljoetilsynTemplatesLead'))).toBe(
      'Vælg tjekliste pr. opgave. En ejendom kan afvige fra standarden. Beholdernes tjekliste følger beholdertypen.');
    expect(text(q('#complianceMiljoetilsynPropBar'))).toContain('Tjeklister til');
    expect(all('.complianceMiljoetilsynTask .complianceMiljoetilsynTaskCount').map(text)).toEqual(['1 ejendom', '1 ejendom']);
    expect(all('.complianceMiljoetilsynTask td:first-child b').map(text)).toEqual(['Vandsystem', 'Gylleudslusning (4 afsnit)']);
    const forAll = all('.complianceMiljoetilsynForAll') as HTMLSelectElement[];
    expect(forAll.map(selected)).toEqual(['Vandsystem', 'Gylleudslusning']);
    expect(Array.from(forAll[1].options).map(text)).toEqual(['Gylleudslusning', 'Vandsystem', 'Eget vandtjek', 'Ingen skabelon – opgaven oprettes ikke']);
    const shown = all('.complianceMiljoetilsynThisProperty') as HTMLSelectElement[];
    expect(shown.map(selected)).toEqual(['Eget vandtjek', 'Standard']);
    expect(all('.complianceMiljoetilsynDiffers')).toHaveLength(1);
    expect(all('.complianceMiljoetilsynTankTask').map(r => Array.from(r.querySelectorAll('td')).map(text))).toEqual([
      ['Gyllebeholder 1 (åben)', 'Gyllebeholder: flydelag lock fast efter type', '–'],
      ['Gyllebeholder 2 (lukket, med alarm)', 'Ingen skabelon – ingen kontrol', '–'],
    ]);
    expect(all('.complianceMiljoetilsynTankTask select')).toHaveLength(0);
  });

  it('"Gemmes som Miljøtilsyn" sends the choices for all and per property, then starts a run', async () => {
    await render();
    choose(all('.complianceMiljoetilsynForAll')[0] as HTMLSelectElement, 'Ingen skabelon – opgaven oprettes ikke');
    choose(all('.complianceMiljoetilsynThisProperty')[0] as HTMLSelectElement, 'Standard');
    choose(all('.complianceMiljoetilsynThisProperty')[1] as HTMLSelectElement, 'Eget vandtjek');
    await settle();
    q<HTMLButtonElement>('#complianceMiljoetilsynTemplatesSave')!.click();
    await settle();

    expect(service.saveTemplates).toHaveBeenCalledWith({
      propertyIds: [5],
      forAll: [
        {setTemplateId: 11, controlTemplateId: null, noTemplate: true},
        {setTemplateId: 21, controlTemplateId: 2, noTemplate: false},
      ],
      properties: [{propertyId: 5, choices: [
        {setTemplateId: 11, controlTemplateId: null, noTemplate: false},
        {setTemplateId: 21, controlTemplateId: 3, noTemplate: false},
      ]}],
    });
    expect(rollouts.startRun).toHaveBeenCalledWith(9);
    expect(text(q('#complianceMiljoetilsynTemplatesError'))).toBe('Kontrollen er slettet');
  });

  it('a finished run opens Planlægning with the setup; "Tilbage" opens step 2', async () => {
    await render();
    fixture.componentInstance.rolloutId = 9;
    fixture.componentInstance.onRunningChange(false, true, 0);
    expect(router.navigate).toHaveBeenCalledWith([`${COMPLIANCE_MODULE_URL}/planning`], {queryParams: {propertyId: 5, rolloutId: 9}});

    fixture.componentInstance.onRunningChange(false, true, 1);
    expect(fixture.componentInstance.runFailed).toBe(true);

    q<HTMLButtonElement>('#complianceMiljoetilsynTemplatesBack')!.click();
    expect(router.navigate).toHaveBeenCalledWith([MILJOETILSYN_SECTIONS_URL], {queryParams: {propertyIds: '5'}});
  });
});

describe('ComplianceMiljoetilsynTemplatesPageComponent outside compliance-module', () => {
  it('is created without a rollouts service from its route: it provides its own', async () => {
    TestBed.configureTestingModule({
      imports: [ComplianceMiljoetilsynTemplatesPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceMiljoetilsynService, useValue: {templates: vi.fn(() => of({success: true, message: '', model: TEMPLATES}))}},
        {provide: ApiBaseService, useValue: {}},
        {provide: Router, useValue: {navigate: vi.fn(() => Promise.resolve(true))}},
        {provide: ActivatedRoute, useValue: {snapshot: {queryParamMap: convertToParamMap({propertyIds: '5'})}}},
      ],
    });
    const fixture = TestBed.createComponent(ComplianceMiljoetilsynTemplatesPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();

    expect(fixture.debugElement.injector.get(ComplianceRolloutsService)).toBeInstanceOf(ComplianceRolloutsService);
    fixture.destroy();
  });
});
