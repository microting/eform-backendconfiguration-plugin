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
import {ComplianceTemplateEditorComponent, FIELD_PRESETS} from './template-editor.component';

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

/** Roadmap S2: "+ OK / Ikke OK" and "+ Ja / Nej" add a single choice with two Danish answers. */
describe('ComplianceTemplateEditorComponent, answer presets', () => {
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

  it('adds an "OK / Ikke OK" and a "Ja / Nej" single choice, labelled by the user, and saves them in Danish', async () => {
    setUp(vandsystem());
    await render();
    expect(q('#complianceEditorAddPreset-okNotOk')!.textContent!.trim()).toBe('+ OK / Ikke OK');
    expect(q('#complianceEditorAddPreset-yesNo')!.textContent!.trim()).toBe('+ Ja / Nej');

    await click('#complianceEditorAddPreset-okNotOk');
    expect(q<HTMLSelectElement>('#complianceField-2Type')!.selectedOptions[0].textContent!.trim()).toBe('Enkeltvalg');
    expect(Array.from(fixture.nativeElement.querySelectorAll('[id^="complianceField-2Option-"]'))
      .map((e: any) => e.value)).toEqual(['OK', 'Ikke OK']);
    await type('#complianceField-2Label', 'Foderanlæg');
    await click('#complianceEditorAddPreset-yesNo');
    await type('#complianceField-3Label', 'Utætheder');

    await click('#complianceEditorSaveBtn');

    const [ok, yesNo] = sent().fields.slice(2);
    const answers = (f: ComplianceFieldModel) => f.options.map(o => [o.key, o.texts.map(t => [t.languageId, t.text])]);
    expect([ok.fieldType, yesNo.fieldType]).toEqual(['SingleSelect', 'SingleSelect']);
    expect(answers(ok)).toEqual([[null, [[DANISH, 'OK']]], [null, [[DANISH, 'Ikke OK']]]]);
    expect(answers(yesNo)).toEqual([[null, [[DANISH, 'Ja']]], [null, [[DANISH, 'Nej']]]]);
    expect([ok.displayIndex, yesNo.displayIndex]).toEqual([2, 3]);
  });

  it('keeps the presets as plain data: OK / Ikke OK and Ja / Nej', () => {
    expect(FIELD_PRESETS.okNotOk.options).toEqual(['OK', 'Ikke OK']);
    expect(FIELD_PRESETS.yesNo.options).toEqual(['Ja', 'Nej']);
  });

  it('offers no preset on a locked template', async () => {
    setUp(vandsystem({isLocked: true}));
    await render();
    expect(q('#complianceEditorAddPreset-okNotOk')).toBeNull();
  });
});
