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
  options: [
    {id: 1, name: 'Vandsystem', folder: 'Miljøtilsyn › Kontrolplan', points: ['Er vandet rent?', 'Er trykket i orden?']},
    {id: 2, name: 'Gylleudslusning', folder: 'Miljøtilsyn › Miljøteknologi', points: ['Punkt A', 'Punkt B', 'Punkt C', 'Punkt D']},
    {id: 3, name: 'Eget vandtjek', folder: null, points: ['Tjek 1']},
  ],
  tasks: [
    {setTemplateId: 11, name: 'Vandsystem', group: 'Kontrolplan', ownTemplateId: 1, perSection: false, controlTemplateId: null, noTemplate: false},
    {setTemplateId: 21, name: 'Gylleudslusning', group: 'Miljøteknologi', ownTemplateId: 2, perSection: true, controlTemplateId: null, noTemplate: false},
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
  }, {
    propertyId: 6,
    name: 'Bedriften I/S',
    choices: [
      {setTemplateId: 11, controlTemplateId: null, noTemplate: false},
      {setTemplateId: 21, controlTemplateId: null, noTemplate: false},
    ],
    sectionCount: 0,
    tanks: [],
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
        {provide: ActivatedRoute, useValue: {snapshot: {queryParamMap: convertToParamMap({propertyIds: '5,6'})}}},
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

  it('groups the tasks per area, with Skallen\'s optgroups, "N punkter", the sectionless warning and the tanks fixed by type', async () => {
    await render();

    expect(service.templates).toHaveBeenCalledWith([5, 6]);
    expect(text(q('#complianceMiljoetilsynTemplatesLead'))).toBe(
      'Vælg tjekliste pr. opgave. En ejendom kan afvige fra standarden. Beholdernes tjekliste følger beholdertypen.');
    expect(text(q('#complianceMiljoetilsynPropBar'))).toContain('Tjeklister til');
    expect(all('.complianceMiljoetilsynTaskGroup h3').map(text)).toEqual(['Kontrolplan', 'Miljøteknologi']);
    expect(all('.complianceMiljoetilsynTaskTitle').map(text)).toEqual(['Kontrol af vandsystem', 'Gylleudslusning pr. staldafsnit']);
    expect(all('.complianceMiljoetilsynTaskCount').map(text)).toEqual(['Vandsystem · 2 ejendomme', 'Gylleudslusning · 2 ejendomme · 4 afsnit']);

    const forAll = all('.complianceMiljoetilsynForAll') as HTMLSelectElement[];
    expect(forAll.map(selected)).toEqual(['Vandsystem', 'Gylleudslusning']);
    expect(Array.from(forAll[0].querySelectorAll('optgroup')).map(g => g.label))
      .toEqual(['Til vandsystem', 'Miljøtilsyn › Miljøteknologi', 'Uden mappe']);
    expect(Array.from(forAll[0].options).map(text))
      .toEqual(['Vandsystem', 'Gylleudslusning', 'Eget vandtjek', 'Ingen skabelon – opgaven oprettes ikke']);
    expect(all('.complianceMiljoetilsynPoints').map(text)).toEqual(['2 punkter: Er vandet rent? · Er trykket i orden?', '4 punkter: Punkt A · Punkt B · Punkt C …']);
    expect(text(q('.complianceMiljoetilsynNoSectionsChip'))).toContain('Ingen afsnit – ingen kontrol: Bedriften I/S');

    expect(all('.complianceMiljoetilsynExpand').map(text)).toEqual([
      'expand_more Anden skabelon på enkelte ejendomme 1 afviger', 'expand_more Anden skabelon på enkelte ejendomme']);
    expect(all('.complianceMiljoetilsynDiffers').map(text)).toEqual(['1 afviger']);
    expect(all('.complianceMiljoetilsynExceptions')).toHaveLength(0);

    expect(all('.complianceMiljoetilsynTankTask').map(r => text(r.querySelector('.complianceMiljoetilsynTankLabel')))).toEqual([
      'Gyllebeholder 1 (åben)', 'Gyllebeholder 2 (lukket, med alarm)']);
    expect(all('.complianceMiljoetilsynTankTask').map(r => text(r.lastElementChild))).toEqual([
      'lock Gyllebeholder: flydelag', 'Ingen skabelon – ingen kontrol']);
    expect(all('.complianceMiljoetilsynTankTask select')).toHaveLength(0);
  });

  it('one property with an override still shows the expander and badge; a checklist without points shows no "0 punkter"', async () => {
    const single = structuredClone(TEMPLATES);
    single.tasks.push({setTemplateId: 31, name: 'Luftrensning', group: 'Miljøteknologi', isTechnology: true, ownTemplateId: 9,
      perSection: false, controlTemplateId: null, noTemplate: false});
    single.properties = [{...single.properties[0], tanks: [],
      choices: [...single.properties[0].choices, {setTemplateId: 31, controlTemplateId: null, noTemplate: false}]}];
    service.templates.mockReturnValue(ok(single));
    await render();

    // Vandsystem differs on the only property: its expander and "1 afviger" stay; the others have none to show.
    expect(all('.complianceMiljoetilsynExpand').map(text)).toEqual(['expand_more Anden skabelon på enkelte ejendomme 1 afviger']);
    q<HTMLButtonElement>('.complianceMiljoetilsynExpand')!.click();
    await settle();
    choose(q<HTMLSelectElement>('.complianceMiljoetilsynThisProperty')!, 'Som alle (Vandsystem)');
    await settle();
    expect(all('.complianceMiljoetilsynDiffers')).toHaveLength(0);

    // Luftrensning's own checklist is not among the options: no points, so no line.
    expect(all('.complianceMiljoetilsynTask[data-set-template-id="31"] .complianceMiljoetilsynPoints')).toHaveLength(0);
    expect(all('.complianceMiljoetilsynPoints').map(text)).toEqual(['2 punkter: Er vandet rent? · Er trykket i orden?', '4 punkter: Punkt A · Punkt B · Punkt C …']);
  });

  it('"Anden skabelon på enkelte ejendomme" opens a row per property; the one that differs is tinted', async () => {
    await render();
    q<HTMLButtonElement>('.complianceMiljoetilsynTask[data-set-template-id="11"] .complianceMiljoetilsynExpand')!.click();
    await settle();

    const rows = all('.complianceMiljoetilsynExceptionRow');
    expect(rows.map(r => text(r.querySelector('td')))).toEqual(['Lerhøjgaard I/S', 'Bedriften I/S']);
    expect((all('.complianceMiljoetilsynThisProperty') as HTMLSelectElement[]).map(selected)).toEqual(['Eget vandtjek', 'Som alle (Vandsystem)']);
    expect(rows[0].classList).toContain('compliance-mt-differs-row');
    expect(rows[1].classList).not.toContain('compliance-mt-differs-row');
    expect(text(q('.complianceMiljoetilsynExpand'))).toContain('Skjul ejendomme');

    choose(all('.complianceMiljoetilsynThisProperty')[0] as HTMLSelectElement, 'Som alle (Vandsystem)');
    await settle();
    expect(all('.complianceMiljoetilsynDiffers')).toHaveLength(0);
  });

  it('"Gemmes som Miljøtilsyn" sends the choices for all and per property, then starts a run', async () => {
    await render();
    choose(all('.complianceMiljoetilsynForAll')[0] as HTMLSelectElement, 'Ingen skabelon – opgaven oprettes ikke');
    q<HTMLButtonElement>('.complianceMiljoetilsynTask[data-set-template-id="11"] .complianceMiljoetilsynExpand')!.click();
    await settle();
    choose(all('.complianceMiljoetilsynThisProperty')[0] as HTMLSelectElement, 'Som alle (ingen)');
    choose(all('.complianceMiljoetilsynThisProperty')[1] as HTMLSelectElement, 'Eget vandtjek');
    await settle();
    q<HTMLButtonElement>('#complianceMiljoetilsynTemplatesSave')!.click();
    await settle();

    expect(service.saveTemplates).toHaveBeenCalledWith({
      propertyIds: [5, 6],
      forAll: [
        {setTemplateId: 11, controlTemplateId: null, noTemplate: true},
        {setTemplateId: 21, controlTemplateId: 2, noTemplate: false},
      ],
      properties: [
        {propertyId: 5, choices: [
          {setTemplateId: 11, controlTemplateId: null, noTemplate: false},
          {setTemplateId: 21, controlTemplateId: null, noTemplate: false},
        ]},
        {propertyId: 6, choices: [
          {setTemplateId: 11, controlTemplateId: 3, noTemplate: false},
          {setTemplateId: 21, controlTemplateId: null, noTemplate: false},
        ]},
      ],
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
    expect(router.navigate).toHaveBeenCalledWith([MILJOETILSYN_SECTIONS_URL], {queryParams: {propertyIds: '5,6'}});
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
