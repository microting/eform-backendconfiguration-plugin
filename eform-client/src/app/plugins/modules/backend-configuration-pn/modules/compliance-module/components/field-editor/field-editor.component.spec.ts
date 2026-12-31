import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {FREQUENCY_OPTIONS} from '../../consts/frequency-options';
import {ComplianceFieldModel, FieldFrequencyUnit} from '../../models/compliance-templates.models';
import {COMPLIANCE_FIELD_TYPES, ComplianceFieldEditorComponent} from './field-editor.component';

const DANISH = 1;

function field(overrides: Partial<ComplianceFieldModel> = {}): ComplianceFieldModel {
  return {
    fieldId: null, fieldKey: null, fieldType: 'Text', required: false, displayIndex: 0,
    texts: [{languageId: DANISH, label: 'Drikkenipler virker', description: ''}],
    options: [], unitName: null, minValue: null, maxValue: null, decimalCount: null,
    frequencyUnit: null, frequencyEvery: null, retired: false, rules: [],
    ...overrides,
  };
}

describe('ComplianceFieldEditorComponent', () => {
  let fixture: ComponentFixture<ComplianceFieldEditorComponent>;

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [ComplianceFieldEditorComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  async function render(model: ComplianceFieldModel, readOnly = false): Promise<void> {
    fixture = TestBed.createComponent(ComplianceFieldEditorComponent);
    fixture.componentRef.setInput('field', model);
    fixture.componentRef.setInput('languageId', DANISH);
    fixture.componentRef.setInput('fallbackLanguageId', DANISH);
    fixture.componentRef.setInput('readOnly', readOnly);
    fixture.componentRef.setInput('idPrefix', 'f');
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const optionTexts = (selector: string): string[] =>
    Array.from(q<HTMLSelectElement>(selector)!.options).map(o => o.textContent!.trim());

  it('offers exactly the eleven field types', async () => {
    await render(field());

    expect(COMPLIANCE_FIELD_TYPES).toEqual(['Text', 'Number', 'CheckBox', 'SingleSelect', 'MultiSelect', 'Date',
      'Comment', 'Picture', 'Signature', 'ShowPdf', 'None']);
    expect(optionTexts('#fType')).toEqual(['Tekst', 'Tal', 'Tjekpunkt', 'Enkeltvalg', 'Flervalg', 'Dato', 'Kommentar',
      'Billede', 'Underskrift', 'SOP (PDF)', 'Infotekst']);
  });

  it('offers the ten frequency values of part 1 in order, Altid first', async () => {
    await render(field());

    expect(optionTexts('#fFrequency')).toEqual([
      'Altid', 'Hver uge', 'Hver 2. uge', 'Hver 3. uge', 'Hver 4. uge',
      'Hver måned', 'Hver 3. måned', 'Hver 6. måned', 'Hver 12. måned', 'Aldrig',
    ]);
    expect(FREQUENCY_OPTIONS.map(o => [o.unit, o.every])).toEqual([
      [null, null],
      [FieldFrequencyUnit.Week, 1], [FieldFrequencyUnit.Week, 2], [FieldFrequencyUnit.Week, 3], [FieldFrequencyUnit.Week, 4],
      [FieldFrequencyUnit.Month, 1], [FieldFrequencyUnit.Month, 3], [FieldFrequencyUnit.Month, 6], [FieldFrequencyUnit.Month, 12],
      [FieldFrequencyUnit.Never, null],
    ]);
  });

  it('sets the chosen frequency on the field', async () => {
    const model = field();
    await render(model);

    const select = q<HTMLSelectElement>('#fFrequency')!;
    expect(select.selectedIndex).toBe(0);
    select.selectedIndex = 5;
    select.dispatchEvent(new Event('change'));

    expect([model.frequencyUnit, model.frequencyEvery]).toEqual([FieldFrequencyUnit.Month, 1]);
  });

  it('shows unit, min, max and decimals only for Number', async () => {
    for (const fieldType of COMPLIANCE_FIELD_TYPES) {
      await render(field({fieldType}));
      const shown = ['#fUnit', '#fMin', '#fMax', '#fDecimals'].map(s => q(s) !== null);
      expect(shown, fieldType).toEqual(Array(4).fill(fieldType === 'Number'));
      fixture.destroy();
    }
  });

  it('keeps the type of a stored field, as the server refuses a change', async () => {
    await render(field({fieldId: 11, fieldType: 'CheckBox'}));
    expect(q<HTMLSelectElement>('#fType')!.disabled).toBe(true);

    fixture.destroy();
    await render(field());
    expect(q<HTMLSelectElement>('#fType')!.disabled).toBe(false);
  });

  it('marks a retired field "udgået" and keeps it read-only', async () => {
    await render(field({fieldId: 12, fieldType: 'Number', retired: true, unitName: 'm³'}));

    expect(q('#fRetired')!.textContent!.trim()).toBe('udgået');
    for (const selector of ['#fType', '#fLabel', '#fDescription', '#fUnit', '#fMin', '#fMax', '#fDecimals', '#fFrequency']) {
      expect(q<HTMLInputElement>(selector)!.disabled, selector).toBe(true);
    }
    expect(q('#fRemove')).toBeNull();
    expect(q('#fRuleAdd')).toBeNull();
  });

  it('shows no "udgået" on a live field', async () => {
    await render(field({fieldId: 12}));

    expect(q('#fRetired')).toBeNull();
    expect(q<HTMLInputElement>('#fLabel')!.disabled).toBe(false);
  });
});
