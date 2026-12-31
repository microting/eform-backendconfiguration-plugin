import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {EMPTY, of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  ComplianceFieldModel,
  ComplianceTemplateModel,
  ControlTemplateType,
  FieldFrequencyUnit,
} from '../../models/compliance-templates.models';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {COMPLIANCE_TEMPLATES_URL} from '../templates-page/templates-page.component';
import {ComplianceTemplateEditorComponent} from './template-editor.component';

const DANISH = 1;
const ENGLISH = 2;

function field(overrides: Partial<ComplianceFieldModel>): ComplianceFieldModel {
  return {
    fieldId: null, fieldKey: null, fieldType: 'Text', required: false, displayIndex: 0, texts: [],
    options: [], unitName: null, minValue: null, maxValue: null, decimalCount: null,
    frequencyUnit: null, frequencyEvery: null, retired: false, rules: [],
    ...overrides,
  };
}

/** "Vandsystem" of the spec's sketch: a CheckBox and a Number with unit, limits and a monthly frequency. */
function vandsystem(overrides: Partial<ComplianceTemplateModel> = {}): ComplianceTemplateModel {
  return {
    id: 7, type: ControlTemplateType.ScheduledControl, folderId: null, isLocked: false, sourceVersion: null,
    texts: [
      {languageId: DANISH, name: 'Vandsystem', description: ''},
      {languageId: ENGLISH, name: 'Water system', description: ''},
    ],
    fields: [
      field({fieldId: 11, fieldKey: 'a', fieldType: 'CheckBox', displayIndex: 0,
        texts: [{languageId: DANISH, label: 'Drikkenipler virker', description: ''}]}),
      field({fieldId: 12, fieldKey: 'b', fieldType: 'Number', displayIndex: 1, unitName: 'm³', minValue: '0',
        maxValue: '300', frequencyUnit: FieldFrequencyUnit.Month, frequencyEvery: 1,
        texts: [{languageId: DANISH, label: 'Vandmåler aflæst', description: ''}]}),
    ],
    ...overrides,
  };
}

describe('ComplianceTemplateEditorComponent', () => {
  let fixture: ComponentFixture<ComplianceTemplateEditorComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let router: {navigate: ReturnType<typeof vi.fn>};

  function setUp(template: ComplianceTemplateModel): void {
    service = {
      getTemplate: vi.fn(() => of({success: true, message: '', model: structuredClone(template)})),
      getFolders: vi.fn(() => of({success: true, message: '', model: [
        {id: 3, name: 'Kontrolplan', parentId: null, sortOrder: 1, isLocked: true, templateCount: 1, children: []},
        {id: 4, name: 'Egne', parentId: null, sortOrder: 2, isLocked: false, templateCount: 0, children: []},
      ]})),
      getPreview: vi.fn(() => of({success: true, message: '', model: []})),
      updateTemplate: vi.fn(() => of({success: true, message: ''})),
      copyTemplate: vi.fn(() => of({success: true, message: '', model: 99})),
    };
    router = {navigate: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceTemplateEditorComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceTemplatesService, useValue: service},
        {provide: Router, useValue: router},
        {provide: ActivatedRoute, useValue: {paramMap: of(convertToParamMap({id: '7'}))}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  }

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceTemplateEditorComponent);
    await refresh();
  }

  async function refresh(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string): string => q(selector)!.textContent!.trim();

  async function type(selector: string, value: string): Promise<void> {
    const input = q<HTMLInputElement>(selector)!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await refresh();
  }

  async function click(selector: string): Promise<void> {
    q<HTMLButtonElement>(selector)!.click();
    await refresh();
  }

  /** The body of the one PUT sent. */
  const sent = (): ComplianceTemplateModel => {
    expect(service.updateTemplate).toHaveBeenCalledTimes(1);
    return service.updateTemplate.mock.calls[0][0] as ComplianceTemplateModel;
  };

  it('opens the template with its fields, in Danish first', async () => {
    setUp(vandsystem());
    await render();

    expect(service.getTemplate).toHaveBeenCalledWith(7);
    expect(text('#complianceEditorTitle')).toBe('Vandsystem');
    expect(q<HTMLInputElement>('#complianceEditorName')!.value).toBe('Vandsystem');
    expect(text('#complianceEditorField-0')).toContain('Drikkenipler virker');
    expect(text('#complianceEditorField-0')).toContain('Tjekpunkt');
    expect(text('#complianceEditorField-1')).toContain('Tal');
    expect(text('#complianceEditorField-1')).toContain('Hver måned');
    // Skallen's top bar and field rows: Annullér, check Gem tjekliste, the "klik for at redigere" count, the arrows.
    expect(text('#complianceEditorCancelBtn')).toBe('Annullér');
    expect(text('#complianceEditorSaveLabel')).toBe('Gem tjekliste');
    expect(text('#complianceEditorFieldCount')).toContain('klik for at redigere');
    expect(q<HTMLButtonElement>('#complianceEditorFieldUp-0')!.disabled).toBe(true);
    await click('#complianceEditorFieldDown-0');
    expect(text('#complianceEditorField-0')).toContain('Tal');
    expect(text('#complianceEditorField-1')).toContain('Drikkenipler virker');
    // Sprog sits behind "Skift sprog" until asked for.
    expect(q('#complianceEditorLanguage')).toBeNull();
    expect(text('#complianceEditorChangeLanguage')).toBe('Skift sprog');
    await click('#complianceEditorChangeLanguage');
    expect(q('#complianceEditorChangeLanguage')).toBeNull();
    expect(Array.from(q<HTMLSelectElement>('#complianceEditorLanguage')!.options).map(o => o.textContent!.trim()))
      .toEqual(['Dansk', 'English']);
    expect(service.getPreview).toHaveBeenCalledWith(7, DANISH);
  });

  it('accepts "2,5" and sends "2.5"', async () => {
    setUp(vandsystem());
    await render();
    await click('#complianceEditorFieldToggle-1');
    await type('#complianceField-1Min', '2,5');
    await type('#complianceField-1Max', ' 300,75 ');

    await click('#complianceEditorSaveBtn');

    const number = sent().fields[1];
    expect([number.minValue, number.maxValue]).toEqual(['2.5', '300.75']);
    expect(number.fieldId).toBe(12);
    expect(sent().fields.map(f => f.displayIndex)).toEqual([0, 1]);
  });

  it('refuses min above max before sending', async () => {
    setUp(vandsystem());
    await render();
    await click('#complianceEditorFieldToggle-1');
    await type('#complianceField-1Min', '400');

    await click('#complianceEditorSaveBtn');

    expect(service.updateTemplate).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Min må ikke være større end maks');
  });

  it('refuses a template without a Danish name before sending', async () => {
    setUp(vandsystem());
    await render();
    await type('#complianceEditorName', '  ');

    await click('#complianceEditorSaveBtn');

    expect(service.updateTemplate).not.toHaveBeenCalled();
    expect(fixture.nativeElement.textContent).toContain('Skabelonen skal have et navn på dansk');
  });

  it('edits the texts of the chosen language', async () => {
    setUp(vandsystem());
    await render();
    await click('#complianceEditorChangeLanguage');
    const language = q<HTMLSelectElement>('#complianceEditorLanguage')!;
    language.selectedIndex = 1;
    language.dispatchEvent(new Event('change'));
    await refresh();

    expect(service.getPreview).toHaveBeenLastCalledWith(7, ENGLISH);
    expect(q<HTMLInputElement>('#complianceEditorName')!.value).toBe('Water system');
    await type('#complianceEditorName', 'Water supply');
    await click('#complianceEditorSaveBtn');

    expect(sent().texts).toEqual([
      {languageId: DANISH, name: 'Vandsystem', description: ''},
      {languageId: ENGLISH, name: 'Water supply', description: ''},
    ]);
  });

  it('adds a field as Text with frequency Altid', async () => {
    setUp(vandsystem());
    await render();

    await click('#complianceEditorAddField');
    await type('#complianceField-2Label', 'Ingen utætheder');
    await click('#complianceEditorSaveBtn');

    const added = sent().fields[2];
    expect(added).toMatchObject({fieldId: null, fieldType: 'Text', frequencyUnit: null, frequencyEvery: null, displayIndex: 2});
    expect(added.texts).toEqual([{languageId: DANISH, label: 'Ingen utætheder', description: ''}]);
  });

  it('opens a locked template read-only with the notice and "Kopiér til egen"', async () => {
    setUp(vandsystem({isLocked: true, folderId: 3}));
    await render();

    expect(text('#complianceEditorLocked')).toBe('Microting-skabelon, kan ikke redigeres');
    expect(q('#complianceEditorSaveBtn')).toBeNull();
    expect(q('#complianceEditorAddField')).toBeNull();
    expect(q<HTMLInputElement>('#complianceEditorName')!.disabled).toBe(true);
    expect(q<HTMLSelectElement>('#complianceEditorFolder')!.disabled).toBe(true);
    await click('#complianceEditorFieldToggle-1');
    expect(q<HTMLInputElement>('#complianceField-1Min')!.disabled).toBe(true);
    expect(q<HTMLSelectElement>('#complianceField-1Frequency')!.disabled).toBe(true);
    expect(q('#complianceField-1Remove')).toBeNull();

    expect(text('#complianceEditorCopyBtn')).toBe('Kopiér til egen');
    await click('#complianceEditorCopyBtn');
    expect(service.copyTemplate).toHaveBeenCalledWith(7, {folderId: null});
    expect(router.navigate).toHaveBeenCalledWith([COMPLIANCE_TEMPLATES_URL, 99]);
    expect(service.updateTemplate).not.toHaveBeenCalled();
  });

  it('reloads the preview after Gem, not on unsaved edits', async () => {
    setUp(vandsystem());
    await render();
    expect(service.getPreview).toHaveBeenCalledTimes(1);

    await type('#complianceEditorName', 'Vandsystem stald 2');
    await click('#complianceEditorFieldToggle-1');
    await type('#complianceField-1Unit', 'liter');
    expect(service.getPreview).toHaveBeenCalledTimes(1);

    await click('#complianceEditorSaveBtn');

    expect(service.updateTemplate).toHaveBeenCalledTimes(1);
    expect(service.getTemplate).toHaveBeenCalledTimes(2);
    expect(service.getPreview).toHaveBeenCalledTimes(2);
  });

  it('shows the server\'s reason when the save is refused', async () => {
    setUp(vandsystem());
    service.updateTemplate.mockReturnValue(of({success: false, message: 'Skabelonen er låst'}));
    await render();

    await click('#complianceEditorSaveBtn');

    expect(text('#complianceEditorError')).toBe('Skabelonen er låst');
    expect(service.getPreview).toHaveBeenCalledTimes(1);
  });

  it('offers only tenant folders and the scheduled control type', async () => {
    setUp(vandsystem());
    await render();

    const folders = Array.from(q<HTMLSelectElement>('#complianceEditorFolder')!.options);
    expect(folders.map(o => [o.textContent!.trim(), o.disabled])).toEqual(
      [['Uden mappe', false], ['Kontrolplan', true], ['Egne', false]]);
    const types = Array.from(q<HTMLSelectElement>('#complianceEditorType')!.options);
    expect(types.map(o => [o.textContent!.trim(), o.disabled])).toEqual(
      [['Planlagt kontrol', false], ['Logbog', true], ['eBoard-opgave', true]]);
  });

  it('shows that the template can not be opened when its load completes empty (a GET 404)', async () => {
    setUp(vandsystem());
    service.getTemplate.mockReturnValue(EMPTY);
    await render();

    expect(text('#complianceEditorError')).toBe('Skabelonen findes ikke eller kan ikke åbnes.');
    expect(q('#complianceEditorTemplate')).toBeNull();
    expect(service.getPreview).not.toHaveBeenCalled();
    expect(text('#complianceEditorBack')).toBe('Tjeklister');
    await click('#complianceEditorBack');
    expect(router.navigate).toHaveBeenCalledWith([COMPLIANCE_TEMPLATES_URL]);
  });
});
