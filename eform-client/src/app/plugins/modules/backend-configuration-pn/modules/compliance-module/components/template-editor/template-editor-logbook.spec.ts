import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  ComplianceFieldModel,
  ComplianceTemplateModel,
  ControlTemplateType,
  FieldFrequencyUnit,
} from '../../models/compliance-templates.models';
import {ComplianceFeatureFlagsStore} from '../../services/compliance-feature-flags.store';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {ComplianceTemplateTypeDialogComponent} from '../template-type-dialog/template-type-dialog.component';
import {ComplianceTemplateEditorComponent} from './template-editor.component';

const DANISH = 1;
const REMINDER = da['Compliance module: Send a reminder'];

function field(overrides: Partial<ComplianceFieldModel>): ComplianceFieldModel {
  return {
    fieldId: 11, fieldKey: 'a', fieldType: 'Number', required: false, displayIndex: 0,
    texts: [{languageId: DANISH, label: 'Vandmåler aflæst', description: ''}],
    options: [], unitName: null, minValue: null, maxValue: null, decimalCount: null,
    frequencyUnit: FieldFrequencyUnit.Month, frequencyEvery: 1, retired: false, rules: [],
    ...overrides,
  };
}

function template(overrides: Partial<ComplianceTemplateModel> = {}): ComplianceTemplateModel {
  return {
    id: 7, type: ControlTemplateType.ScheduledControl, folderId: null, isLocked: false, sourceVersion: null,
    typeLocked: false, texts: [{languageId: DANISH, name: 'Skadedyr', description: ''}], fields: [field({})],
    ...overrides,
  };
}

/** Roadmap L1: the editor's type row while logbooks are on (the flag off is template-editor.component.spec.ts). */
describe('ComplianceTemplateEditorComponent with logbooks on', () => {
  let fixture: ComponentFixture<ComplianceTemplateEditorComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let dialogOpen: ReturnType<typeof vi.fn>;

  async function render(model: ComplianceTemplateModel, chosen?: ControlTemplateType): Promise<void> {
    service = {
      getTemplate: vi.fn(() => of({success: true, message: '', model: structuredClone(model)})),
      getFolders: vi.fn(() => of({success: true, message: '', model: []})),
      getPreview: vi.fn(() => of({success: true, message: '', model: []})),
      updateTemplate: vi.fn(() => of({success: true, message: ''})),
    };
    dialogOpen = vi.fn(() => ({afterClosed: () => of(chosen)}));
    TestBed.configureTestingModule({
      imports: [ComplianceTemplateEditorComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceTemplatesService, useValue: service},
        {provide: Router, useValue: {navigate: vi.fn()}},
        {provide: ActivatedRoute, useValue: {paramMap: of(convertToParamMap({id: '7'}))}},
        {provide: MatDialog, useValue: {open: dialogOpen}},
      ],
    });
    TestBed.inject(ComplianceFeatureFlagsStore).logbooks.set(true);
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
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
  const text = (selector: string): string => q(selector)!.textContent!.replace(/\s+/g, ' ').trim();

  it('shows the type as a chip with its text instead of the select, and offers Skift type while unused', async () => {
    await render(template());

    expect(q('#complianceEditorType')).toBeNull();
    expect(text('#complianceEditorTypeChip')).toContain('Planlagt kontrol');
    expect(text('#complianceEditorTypeText')).toContain('Udføres med faste frister.');
    expect(q('#complianceEditorChangeType')).not.toBeNull();
    expect(q('#complianceEditorTypeLocked')).toBeNull();
  });

  it('shows the lock line and no Skift type once the template is in use', async () => {
    await render(template({typeLocked: true}));

    expect(q('#complianceEditorChangeType')).toBeNull();
    expect(text('#complianceEditorTypeLocked')).toBe(
      'lock Typen kan ikke skiftes, når skabelonen er taget i brug. Brug Kopiér som anden type.');
  });

  it('Skift type opens the dialog in switch mode, and Gem sends the Logbog without frequencies', async () => {
    await render(template(), ControlTemplateType.Logbook);

    q<HTMLButtonElement>('#complianceEditorChangeType')!.click();
    await refresh();

    expect(dialogOpen).toHaveBeenCalledWith(ComplianceTemplateTypeDialogComponent, expect.objectContaining({
      data: expect.objectContaining({mode: 'switch', currentType: ControlTemplateType.ScheduledControl}),
    }));
    expect(text('#complianceEditorTypeChip')).toContain('Logbog');
    expect(text('#complianceEditorTypeText')).toContain('Medarbejderen finder den under + › Opret logbog.');

    q<HTMLButtonElement>('#complianceEditorSaveBtn')!.click();
    await refresh();
    const sent = service.updateTemplate.mock.calls[0][0] as ComplianceTemplateModel;
    expect(sent.type).toBe(ControlTemplateType.Logbook);
    expect(sent.fields.map(f => [f.frequencyUnit, f.frequencyEvery])).toEqual([[null, null]]);
    expect('typeLocked' in sent).toBe(false);
  });

  it('a Logbog hides Vis feltet and the reminder action in the field editor', async () => {
    await render(template({type: ControlTemplateType.Logbook, fields: [field({fieldType: 'CheckBox', frequencyUnit: null, frequencyEvery: null})]}));

    q<HTMLButtonElement>('#complianceEditorFieldToggle-0')!.click();
    await refresh();

    expect(q('#complianceField-0Frequency')).toBeNull();
    expect(q('#complianceField-0FrequencyOther')).toBeNull();
    q<HTMLButtonElement>('#complianceField-0RuleAdd')!.click();
    await refresh();
    const actions = Array.from(q<HTMLSelectElement>('#complianceField-0RuleAction-0')!.options).map(o => o.textContent!.trim());
    expect(actions).toContain('Opret opfølgning');
    expect(actions).not.toContain(REMINDER);
  });
});
