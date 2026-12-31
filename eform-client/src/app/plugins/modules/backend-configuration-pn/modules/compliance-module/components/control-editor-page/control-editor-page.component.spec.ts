import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlAppliesTo, ControlSetModel} from '../../models/compliance-control-sets.models';
import {
  ComplianceFolderModel,
  ComplianceTemplateListItemModel,
  ControlTemplateType,
} from '../../models/compliance-templates.models';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {ComplianceControlEditorPageComponent, rowsFor, templateGroups} from './control-editor-page.component';

const folder = (id: number, name: string, isLocked: boolean, children: ComplianceFolderModel[] = []): ComplianceFolderModel =>
  ({id, name, parentId: null, sortOrder: 0, isLocked, templateCount: 0, children});
const template = (id: number, name: string, folderId: number | null, fieldCount = 3): ComplianceTemplateListItemModel =>
  ({id, type: ControlTemplateType.ScheduledControl, name, firstFieldLabels: [], folderId, folderName: null, fieldCount,
    isLocked: false});

const FOLDERS = [
  folder(1, 'Miljøtilsyn', true, [folder(2, 'Kontrolplan', true)]),
  folder(3, 'Årshjul', false, [folder(4, 'Udenfor', false)]),
];
const TEMPLATES = [
  template(10, 'Vandsystem', 2),
  template(20, 'Tagrender', 4),
  template(21, 'Hegn', 4),
  template(22, 'Årsplan', 3),
  template(30, 'Brandslukker', null, 2),
  template(31, 'Gammel', 99),
];

describe('templateGroups', () => {
  it('groups by folder path in tree order, leaves Miljøtilsyn out and puts "Uden mappe" last', () => {
    expect(templateGroups(FOLDERS, TEMPLATES).map(g => [g.path, g.templates.map(t => t.id)])).toEqual([
      ['Årshjul', [22]],
      ['Årshjul › Udenfor', [20, 21]],
      [null, [30, 31]],
    ]);
  });

  it('keeps a Miljøtilsyn template the control already has', () => {
    expect(templateGroups(FOLDERS, TEMPLATES, new Set([10]))[0])
      .toEqual({path: 'Miljøtilsyn › Kontrolplan', templates: [TEMPLATES[0]]});
  });
});

describe('rowsFor', () => {
  it('keeps the rows of a template the set has and adds new ones on the property, in the order ticked', () => {
    const existing = [
      {controlTemplateId: 10, templateName: 'Vandsystem', sortOrder: 0, appliesTo: ControlAppliesTo.EachStable,
        fallbackRepeatType: 3, fallbackRepeatEvery: 1, rhythmText: '', fieldCount: 3},
      {controlTemplateId: 10, templateName: 'Vandsystem', sortOrder: 1, appliesTo: ControlAppliesTo.EachRoom,
        fallbackRepeatType: null, fallbackRepeatEvery: null, rhythmText: '', fieldCount: 3},
    ];
    expect(rowsFor([30, 10], existing, TEMPLATES).map(r => [r.controlTemplateId, r.appliesTo, r.sortOrder, r.fallbackRepeatType]))
      .toEqual([
        [30, ControlAppliesTo.Property, 0, null],
        [10, ControlAppliesTo.EachStable, 1, 3],
        [10, ControlAppliesTo.EachRoom, 2, null],
      ]);
  });
});

describe('ComplianceControlEditorPageComponent', () => {
  let fixture: ComponentFixture<ComplianceControlEditorPageComponent>;
  let sets: Record<string, ReturnType<typeof vi.fn>>;
  let router: {navigate: ReturnType<typeof vi.fn>};

  function render(set: ControlSetModel | null, routeId?: string): void {
    const id = routeId ?? (set ? String(set.id) : null);
    sets = {
      createSet: vi.fn(() => of({success: true, message: '', model: 7})),
      updateSet: vi.fn(() => of({success: true, message: ''})),
      getSet: vi.fn(() => of({success: true, message: '', model: structuredClone(set)})),
    };
    router = {navigate: vi.fn(() => Promise.resolve(true))};
    TestBed.configureTestingModule({
      imports: [ComplianceControlEditorPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceControlSetsService, useValue: sets},
        {provide: ComplianceTemplatesService, useValue: {
          getFolders: vi.fn(() => of({success: true, message: '', model: FOLDERS})),
          getTemplates: vi.fn(() => of({success: true, message: '', model: TEMPLATES})),
        }},
        {provide: Router, useValue: router},
        {provide: ActivatedRoute, useValue: {snapshot: {paramMap: convertToParamMap(id ? {id} : {})}}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceControlEditorPageComponent);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string): string => q(selector)!.textContent!.trim().replace(/\s+/g, ' ');

  function typeName(value: string): void {
    const input = q<HTMLInputElement>('#complianceControlName')!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    detectChanges(fixture);
  }

  function tick(selector: string, checked = true): void {
    const box = q<HTMLInputElement>(selector)!;
    box.checked = checked;
    box.dispatchEvent(new Event('change'));
    detectChanges(fixture);
  }

  function save(): void {
    q<HTMLButtonElement>('#complianceControlEditorSaveBtn')!.click();
    detectChanges(fixture);
  }

  it('Ny kontrol: the two steps, Skallen\'s note, and refusals before anything is sent', () => {
    render(null);

    expect(text('#complianceControlEditorTitle')).toBe('Ny kontrol');
    expect(text('#complianceControlEditorStep1')).toContain('1 Navngiv');
    expect(text('#complianceControlEditorStep2')).toContain('2 Vælg opgaver');
    expect(text('#complianceControlEditorChosen')).toBe('0 valgt');
    expect(text('#complianceControlEditorCancelBtn')).toBe('Annullér');
    expect(text('#complianceControlEditorSaveBtn')).toContain('Gem opsætning');
    expect(q('#complianceControlEditorBackBtn')).not.toBeNull();
    expect(text('#complianceControlEditorNote')).toContain('Skabelonerne i Miljøtilsyn vises ikke her');
    expect(q('#complianceControlTemplate-10')).toBeNull();
    expect(text('#complianceControlGroup-2')).toContain('Uden mappe');

    save();
    expect(text('#complianceControlEditorError')).toBe('Giv kontrollen et navn.');
    typeName(' miljøtilsyn ');
    save();
    expect(text('#complianceControlEditorError')).toBe('Navnet er allerede brugt.');
    typeName('Årshjul – efterår');
    save();
    expect(text('#complianceControlEditorError')).toBe('Vælg mindst én opgave.');
    expect(sets.createSet).not.toHaveBeenCalled();
  });

  it('"Vælg alle i <mappe>" ticks the folder\'s templates; Gem opsætning sends name and templates in one call', () => {
    render(null);

    typeName('Årshjul – efterår');
    tick('#complianceControlTemplate-30');
    tick('#complianceControlGroupAll-1');
    expect(text('#complianceControlGroup-1')).toContain('2 af 2 valgt');
    expect(q<HTMLInputElement>('#complianceControlGroupAll-2')!.indeterminate).toBe(true);
    expect(text('#complianceControlEditorChosen')).toBe('3 valgt');

    save();
    expect(sets.createSet).toHaveBeenCalledTimes(1);
    const model = sets.createSet.mock.calls[0][0];
    expect(model.name).toBe('Årshjul – efterår');
    expect(model.templates.map((r: {controlTemplateId: number; appliesTo: number}) => [r.controlTemplateId, r.appliesTo]))
      .toEqual([[30, 0], [20, 0], [21, 0]]);
    expect(router.navigate).toHaveBeenCalledWith(['/plugins/backend-configuration-pn/compliance-module', 'program']);
  });

  it('Redigér: opens ticked, shows a per-area row read only and keeps it on save', () => {
    render({
      id: 4, name: 'Vandrunde', description: 'Egen', isLocked: false,
      templates: [
        {controlTemplateId: 20, templateName: 'Tagrender', sortOrder: 0, appliesTo: ControlAppliesTo.EachOutdoor,
          fallbackRepeatType: null, fallbackRepeatEvery: null, rhythmText: '', fieldCount: 3},
        {controlTemplateId: 10, templateName: 'Vandsystem', sortOrder: 1, appliesTo: ControlAppliesTo.Property,
          fallbackRepeatType: null, fallbackRepeatEvery: null, rhythmText: '', fieldCount: 3},
      ],
    });

    expect(sets.getSet).toHaveBeenCalledWith(4);
    expect(text('#complianceControlEditorTitle')).toBe('Redigér kontrol');
    expect(q<HTMLInputElement>('#complianceControlTemplate-20')!.checked).toBe(true);
    expect(q<HTMLInputElement>('#complianceControlTemplate-10')!.checked).toBe(true);
    expect(text('[data-applies-to-readonly="20"]')).toBe('Hver udendørs');
    expect(q('[data-applies-to-readonly="10"]')).toBeNull();
    expect(q('select')).toBeNull();

    tick('#complianceControlTemplate-10', false);
    save();
    expect(sets.updateSet).toHaveBeenCalledWith(4, expect.objectContaining({
      name: 'Vandrunde', description: 'Egen',
      templates: [expect.objectContaining({controlTemplateId: 20, appliesTo: ControlAppliesTo.EachOutdoor, sortOrder: 0})],
    }));
    expect(router.navigate).toHaveBeenCalledWith(['/plugins/backend-configuration-pn/compliance-module', 'program']);
  });

  it('an id that is not a number goes back to Program instead of opening the new form', () => {
    render(null, 'abc');

    expect(router.navigate).toHaveBeenCalledWith(['/plugins/backend-configuration-pn/compliance-module', 'program']);
    expect(sets.getSet).not.toHaveBeenCalled();
    expect(q('#complianceControlName')).toBeNull();
  });

  it('a locked control (Miljøtilsyn) is not opened for editing: back to Program', () => {
    render({id: 1, name: 'Miljøtilsyn', description: null, isLocked: true, templates: []});

    expect(sets.getSet).toHaveBeenCalledWith(1);
    expect(router.navigate).toHaveBeenCalledWith(['/plugins/backend-configuration-pn/compliance-module', 'program']);
    expect(q('#complianceControlName')).toBeNull();
  });

  it('Annullér and the back arrow go back to Program without saving', () => {
    render(null);

    q<HTMLButtonElement>('#complianceControlEditorCancelBtn')!.click();
    q<HTMLButtonElement>('#complianceControlEditorBackBtn')!.click();
    expect(router.navigate).toHaveBeenCalledTimes(2);
    expect(sets.createSet).not.toHaveBeenCalled();
    expect(sets.updateSet).not.toHaveBeenCalled();
  });
});
