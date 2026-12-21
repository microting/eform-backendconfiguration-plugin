import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  ComplianceFieldModel,
  ComplianceTemplateModel,
  ControlTemplateType,
  FieldFrequencyUnit,
  FieldRuleAction,
  FieldRuleCondition,
} from '../../models/compliance-templates.models';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {ComplianceTemplateEditorComponent} from '../template-editor/template-editor.component';
import {
  COMPLIANCE_FIELD_TYPES,
  ComplianceFieldEditorComponent,
  SOP_MAX_BYTES,
  fieldErrors,
  hasPictureFieldShownAlways,
} from './field-editor.component';

const DANISH = 1;
const TEMPLATE_ID = 7;
const PHOTO_WARNING = 'Kræv foto virker kun, når skabelonen har et billedfelt, der vises Altid';

function field(overrides: Partial<ComplianceFieldModel> = {}): ComplianceFieldModel {
  return {
    fieldId: null, fieldKey: null, fieldType: 'Text', required: false, displayIndex: 0,
    texts: [{languageId: DANISH, label: 'Felt', description: ''}],
    options: [], unitName: null, minValue: null, maxValue: null, decimalCount: null,
    frequencyUnit: null, frequencyEvery: null, retired: false, rules: [],
    ...overrides,
  };
}

/** A CheckBox whose "Nej" demands a photo. */
function photoRuleField(): ComplianceFieldModel {
  return field({
    fieldId: 11, fieldKey: 'a', fieldType: 'CheckBox',
    rules: [{condition: FieldRuleCondition.Equals, conditionValue: 'unchecked', action: FieldRuleAction.RequirePhoto,
      actionValue: null}],
  });
}

function template(fields: ComplianceFieldModel[]): ComplianceTemplateModel {
  return {
    id: TEMPLATE_ID, type: ControlTemplateType.ScheduledControl, folderId: null, isLocked: false, sourceVersion: null,
    texts: [{languageId: DANISH, name: 'Stald', description: ''}], fields,
  };
}

function pdf(name = 'sop.pdf', type = 'application/pdf', size?: number): File {
  const file = new File(['%PDF-1.4'], name, {type});
  if (size !== undefined) {
    Object.defineProperty(file, 'size', {value: size});
  }
  return file;
}

describe('ComplianceFieldEditorComponent (part 4: Signature, SOP and info text)', () => {
  let fixture: ComponentFixture<ComplianceFieldEditorComponent>;
  let editorFixture: ComponentFixture<ComplianceTemplateEditorComponent> | undefined;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let editorTemplate: ComplianceTemplateModel;

  beforeEach(() => {
    editorTemplate = template([]);
    service = {
      getTemplate: vi.fn(() => of({success: true, message: '', model: structuredClone(editorTemplate)})),
      getFolders: vi.fn(() => of({success: true, message: '', model: []})),
      getPreview: vi.fn(() => of({success: true, message: '', model: []})),
      updateTemplate: vi.fn(() => of({success: true, message: ''})),
      uploadSop: vi.fn(() => of({success: true, message: '', model: {fileName: 'Rengøring.pdf', uploadedAt: null}})),
      deleteSop: vi.fn(() => of({success: true, message: ''})),
      downloadSop: vi.fn(() => of(new Blob([]))),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceFieldEditorComponent, ComplianceTemplateEditorComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceTemplatesService, useValue: service},
        {provide: Router, useValue: {navigate: vi.fn()}},
        {provide: ActivatedRoute, useValue: {paramMap: of(convertToParamMap({id: String(TEMPLATE_ID)}))}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    editorFixture?.destroy();
    editorFixture = undefined;
  });

  async function render(model: ComplianceFieldModel, inputs: {templateId?: number | null; photoFieldAlways?: boolean} = {}) {
    fixture?.destroy();
    fixture = TestBed.createComponent(ComplianceFieldEditorComponent);
    fixture.componentRef.setInput('field', model);
    fixture.componentRef.setInput('languageId', DANISH);
    fixture.componentRef.setInput('fallbackLanguageId', DANISH);
    fixture.componentRef.setInput('idPrefix', 'f');
    fixture.componentRef.setInput('templateId', inputs.templateId === undefined ? TEMPLATE_ID : inputs.templateId);
    if (inputs.photoFieldAlways !== undefined) {
      fixture.componentRef.setInput('photoFieldAlways', inputs.photoFieldAlways);
    }
    await refresh(fixture);
  }

  async function refresh(f: ComponentFixture<unknown>): Promise<void> {
    detectChanges(f);
    await f.whenStable();
    detectChanges(f);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string): string => q(selector)!.textContent!.trim();

  async function choose(file: File): Promise<void> {
    const input = q<HTMLInputElement>('#fSopInput')!;
    Object.defineProperty(input, 'files', {value: [file], configurable: true});
    input.dispatchEvent(new Event('change'));
    await refresh(fixture);
  }

  it('offers Underskrift, SOP (PDF) and Infotekst after the eight, with Påkrævet only for Underskrift and no rules for the three', async () => {
    await render(field());
    const options = Array.from(q<HTMLSelectElement>('#fType')!.options).map(o => o.textContent!.trim());
    expect(COMPLIANCE_FIELD_TYPES.slice(8)).toEqual(['Signature', 'ShowPdf', 'None']);
    expect(options.slice(8)).toEqual(['Underskrift', 'SOP (PDF)', 'Infotekst']);

    for (const [fieldType, required] of [['Signature', true], ['ShowPdf', false], ['None', false]] as const) {
      await render(field({fieldId: 20, fieldType}));
      expect(q('#fRequired') !== null, fieldType).toBe(required);
      expect(q('#fOptions'), fieldType).toBeNull();
      expect(q('#fNumber'), fieldType).toBeNull();
      expect(q('#fRules'), fieldType).toBeNull();
      expect(q('#fRuleAdd'), fieldType).toBeNull();
    }
    await render(field({fieldId: 21, fieldType: 'None'}));
    expect(text('#fInfoHint')).toBe('Infoteksten vises som et kort i appen');

    // A new field turned into a SOP or an info text is no longer required: the server would refuse it.
    const changed = field({required: true});
    await render(changed);
    const select = q<HTMLSelectElement>('#fType')!;
    select.selectedIndex = COMPLIANCE_FIELD_TYPES.indexOf('ShowPdf');
    select.dispatchEvent(new Event('change'));
    expect([changed.fieldType, changed.required]).toEqual(['ShowPdf', false]);

    // Q2, warn only: "Kræv foto" without a Picture field shown "Altid" is warned about, and "Gem" still saves.
    const withRule = photoRuleField();
    await render(withRule, {photoFieldAlways: false});
    expect(text('#fRulePhotoWarning-0')).toBe(PHOTO_WARNING);
    expect(fieldErrors(withRule)).toEqual([]);
    await render(photoRuleField(), {photoFieldAlways: true});
    expect(q('#fRulePhotoWarning-0')).toBeNull();

    expect(hasPictureFieldShownAlways([field({fieldType: 'Picture'})])).toBe(true);
    expect(hasPictureFieldShownAlways([
      field({fieldType: 'Picture', frequencyUnit: FieldFrequencyUnit.Month, frequencyEvery: 1}),
      field({fieldType: 'Picture', retired: true}),
    ])).toBe(false);

    editorTemplate = template([photoRuleField(),
      field({fieldId: 12, fieldKey: 'b', fieldType: 'Picture', frequencyUnit: FieldFrequencyUnit.Week, frequencyEvery: 2})]);
    editorFixture = TestBed.createComponent(ComplianceTemplateEditorComponent);
    await refresh(editorFixture);
    const editor = editorFixture.nativeElement as HTMLElement;
    (editor.querySelector('#complianceEditorFieldToggle-0') as HTMLButtonElement).click();
    await refresh(editorFixture);
    expect(editor.querySelector('#complianceField-0RulePhotoWarning-0')!.textContent!.trim()).toBe(PHOTO_WARNING);
    const save = editor.querySelector('#complianceEditorSaveBtn') as HTMLButtonElement;
    expect(save.disabled).toBe(false);
    save.click();
    await refresh(editorFixture);
    expect(service.updateTemplate).toHaveBeenCalledTimes(1);
  });

  it('uploads a PDF for a saved SOP field, refuses a non-PDF or a file over 20 MB before posting, and shows Gem skabelonen first for an unsaved one', async () => {
    await render(field({fieldType: 'ShowPdf'}));
    expect(text('#fSopUnsaved')).toBe('Gem skabelonen, før du vedhæfter en PDF');
    expect(q('#fSopChoose')).toBeNull();

    await render(field({fieldId: 30, fieldType: 'ShowPdf'}), {templateId: null});
    expect(q('#fSopUnsaved')).not.toBeNull();

    const sop = field({fieldId: 30, fieldType: 'ShowPdf'});
    await render(sop);
    expect(q('#fSopUnsaved')).toBeNull();
    expect(text('#fSopNone')).toBe('Ingen PDF vedhæftet');
    expect(text('#fSopChoose')).toBe('Vælg PDF');
    expect(text('#fSop')).toContain('Kun PDF-filer på højst 20 MB');
    expect(q('#fSopRemove')).toBeNull();

    await choose(pdf('noter.docx', 'application/vnd.openxmlformats-officedocument.wordprocessingml.document'));
    expect(text('#fSopError')).toBe('Kun PDF-filer på højst 20 MB');
    await choose(pdf('stor.pdf', 'application/pdf', SOP_MAX_BYTES + 1));
    expect(text('#fSopError')).toBe('Kun PDF-filer på højst 20 MB');
    expect(service.uploadSop).not.toHaveBeenCalled();

    const changes = vi.fn();
    fixture.componentInstance.sopChange.subscribe(changes);
    const file = pdf('Rengøring.pdf', 'application/pdf', SOP_MAX_BYTES);
    await choose(file);
    expect(service.uploadSop).toHaveBeenCalledWith(TEMPLATE_ID, 30, file);
    expect(sop.sop).toEqual({fileName: 'Rengøring.pdf', uploadedAt: null});
    expect(q('#fSopError')).toBeNull();
    expect(text('#fSopFile')).toBe('Rengøring.pdf');
    expect(changes).toHaveBeenCalledTimes(1);

    expect(text('#fSopRemove')).toBe('Fjern PDF');
    q<HTMLButtonElement>('#fSopRemove')!.click();
    await refresh(fixture);
    expect(service.deleteSop).toHaveBeenCalledWith(TEMPLATE_ID, 30);
    expect(sop.sop).toBeNull();
    expect(q('#fSopNone')).not.toBeNull();
    expect(changes).toHaveBeenCalledTimes(2);

    service.uploadSop.mockReturnValueOnce(of({success: false, message: 'Filen er ikke en PDF'}));
    await choose(pdf());
    expect(text('#fSopError')).toBe('Filen er ikke en PDF');
    expect(sop.sop).toBeNull();
  });

  it('opens the PDF in a tab opened on the click, closes that tab when the download fails, and falls back without one', async () => {
    const blob = new Blob(['%PDF-1.4'], {type: 'application/pdf'});
    service.downloadSop.mockReturnValue(of(blob));
    const createUrl = vi.fn(() => 'blob:sop');
    const revokeUrl = vi.fn();
    const urlApi = {createObjectURL: URL.createObjectURL, revokeObjectURL: URL.revokeObjectURL};
    Object.assign(URL, {createObjectURL: createUrl, revokeObjectURL: revokeUrl});
    const tab = {location: {href: ''}, close: vi.fn()};
    const open = vi.spyOn(window, 'open').mockReturnValue(tab as unknown as Window);
    try {
      await render(field({fieldId: 30, fieldType: 'ShowPdf', sop: {fileName: 'Rengøring.pdf', uploadedAt: null}}));
      q<HTMLButtonElement>('#fSopFile')!.click();
      await refresh(fixture);
      expect(open).toHaveBeenCalledTimes(1);
      expect(open).toHaveBeenCalledWith('', '_blank');
      expect(service.downloadSop).toHaveBeenCalledWith(TEMPLATE_ID, 30);
      expect(createUrl).toHaveBeenCalledWith(blob);
      expect(tab.location.href).toBe('blob:sop');
      expect(tab.close).not.toHaveBeenCalled();

      service.downloadSop.mockReturnValueOnce(throwError(() => ({error: {message: 'PDF-filen findes ikke'}})));
      q<HTMLButtonElement>('#fSopFile')!.click();
      await refresh(fixture);
      expect(tab.close).toHaveBeenCalledTimes(1);
      expect(text('#fSopError')).toBe('PDF-filen findes ikke');

      open.mockReset();
      open.mockReturnValue(null);
      q<HTMLButtonElement>('#fSopFile')!.click();
      await refresh(fixture);
      expect(open.mock.calls).toEqual([['', '_blank'], ['blob:sop', '_blank']]);
      expect(q('#fSopError')).toBeNull();
    } finally {
      open.mockRestore();
      Object.assign(URL, urlApi);
    }
  });
});
