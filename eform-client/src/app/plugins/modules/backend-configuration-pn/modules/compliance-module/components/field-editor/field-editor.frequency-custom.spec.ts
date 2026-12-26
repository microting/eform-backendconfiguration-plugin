import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  FREQUENCY_NOT_ALLOWED,
  frequencyLabelOf,
  isCustomFrequency,
  isFrequencyAllowed,
} from '../../consts/frequency-options';
import {ComplianceFieldModel, FieldFrequencyUnit} from '../../models/compliance-templates.models';
import {ComplianceFieldEditorComponent, fieldErrors} from './field-editor.component';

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

describe('"Andet …" (every N days, weeks or months)', () => {
  it('knows which values are outside the list', () => {
    expect(isCustomFrequency(FieldFrequencyUnit.Day, 1)).toBe(true);
    expect(isCustomFrequency(FieldFrequencyUnit.Day, 365)).toBe(true);
    expect(isCustomFrequency(FieldFrequencyUnit.Week, 2)).toBe(false);
    expect(isCustomFrequency(FieldFrequencyUnit.Month, 12)).toBe(false);
    expect(isCustomFrequency(null, null)).toBe(false);
    expect(isCustomFrequency(FieldFrequencyUnit.Never, null)).toBe(false);
  });

  it('allows the list, every 1-365 days, 1-52 weeks and 1-24 months, as the server does', () => {
    const cases: [FieldFrequencyUnit | null, number | null, boolean][] = [
      [null, null, true], [FieldFrequencyUnit.Week, 2, true], [FieldFrequencyUnit.Month, 12, true],
      [FieldFrequencyUnit.Never, null, true],
      [FieldFrequencyUnit.Day, 1, true], [FieldFrequencyUnit.Day, 365, true], [FieldFrequencyUnit.Day, 366, false],
      [FieldFrequencyUnit.Day, 0, false], [FieldFrequencyUnit.Day, null, false], [FieldFrequencyUnit.Day, 2.5, false],
      [FieldFrequencyUnit.Week, 5, true], [FieldFrequencyUnit.Week, 52, true], [FieldFrequencyUnit.Week, 53, false],
      [FieldFrequencyUnit.Month, 2, true], [FieldFrequencyUnit.Month, 24, true], [FieldFrequencyUnit.Month, 25, false],
      [FieldFrequencyUnit.Never, 3, false],
    ];
    for (const [unit, every, expected] of cases) {
      expect(isFrequencyAllowed(unit, every), `${unit} ${every}`).toBe(expected);
    }
  });

  it('reports an N out of bounds as a field error', () => {
    expect(fieldErrors(field({frequencyUnit: FieldFrequencyUnit.Day, frequencyEvery: 400})))
      .toEqual([FREQUENCY_NOT_ALLOWED]);
    expect(fieldErrors(field({frequencyUnit: FieldFrequencyUnit.Day, frequencyEvery: 3}))).toEqual([]);
  });

  it('labels values in and outside the list', () => {
    expect(frequencyLabelOf(null, null)).toEqual({key: 'Always', params: {}});
    expect(frequencyLabelOf(FieldFrequencyUnit.Week, 2)).toEqual({key: 'Compliance module: Every 2nd week', params: {}});
    expect(frequencyLabelOf(FieldFrequencyUnit.Day, 1)).toEqual({key: 'Compliance module: Every day', params: {}});
    expect(frequencyLabelOf(FieldFrequencyUnit.Day, 3))
      .toEqual({key: 'Compliance module: Every {{n}}. day', params: {n: 3}});
    expect(frequencyLabelOf(FieldFrequencyUnit.Week, 5))
      .toEqual({key: 'Compliance module: Every {{n}}. week', params: {n: 5}});
    expect(frequencyLabelOf(FieldFrequencyUnit.Month, 18))
      .toEqual({key: 'Compliance module: Every {{n}}. month', params: {n: 18}});
    expect(frequencyLabelOf(FieldFrequencyUnit.Never, 3)).toEqual({key: '', params: {}});
  });
});

describe('ComplianceFieldEditorComponent "Andet …"', () => {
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
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const optionTexts = (selector: string): string[] =>
    Array.from(q<HTMLSelectElement>(selector)!.options).map(o => o.textContent!.trim());

  it('keeps Altid as the default and hides the N row until "Andet …" is chosen', async () => {
    const model = field();
    await render(model);

    expect(q<HTMLSelectElement>('#fFrequency')!.selectedIndex).toBe(0);
    expect(q('#fFrequencyOther')!.textContent!.trim()).toBe('Andet …');
    expect(q('#fFrequencyCustom')).toBeNull();
    expect(q('#fFrequencyDailyWarning')).toBeNull();
    expect([model.frequencyUnit, model.frequencyEvery]).toEqual([null, null]);
  });

  it('opens "Andet …" from Altid at every day, in days', async () => {
    const model = field();
    await render(model);

    q<HTMLButtonElement>('#fFrequencyOther')!.click();
    await settle();

    expect([model.frequencyUnit, model.frequencyEvery]).toEqual([FieldFrequencyUnit.Day, 1]);
    expect(q('#fFrequencyCustom')).not.toBeNull();
    expect(q('#fFrequencyOther')).toBeNull();
    expect(optionTexts('#fFrequencyUnit')).toEqual(['dage', 'uger', 'måneder']);
    expect(q<HTMLInputElement>('#fFrequencyEvery')!.max).toBe('365');
  });

  it('sets every N days and warns that the control becomes daily', async () => {
    const model = field();
    await render(model);
    q<HTMLButtonElement>('#fFrequencyOther')!.click();
    await settle();

    const every = q<HTMLInputElement>('#fFrequencyEvery')!;
    every.value = '3';
    every.dispatchEvent(new Event('input'));
    await settle();

    expect([model.frequencyUnit, model.frequencyEvery]).toEqual([FieldFrequencyUnit.Day, 3]);
    expect(q('#fFrequencyDailyWarning')!.textContent).toContain('gør hele kontrollen daglig');
  });

  it('shows a stored value outside the list in the N row, with no preset selected', async () => {
    await render(field({frequencyUnit: FieldFrequencyUnit.Day, frequencyEvery: 10}));

    expect(q<HTMLSelectElement>('#fFrequency')!.selectedIndex).toBe(-1);
    expect(q<HTMLInputElement>('#fFrequencyEvery')!.value).toBe('10');
    expect(q<HTMLSelectElement>('#fFrequencyUnit')!.selectedIndex).toBe(0);
    expect(q('#fFrequencyDailyWarning')).not.toBeNull();
  });

  it('opens "Andet …" from a listed week value on its own unit and N, and switches to months', async () => {
    const model = field({frequencyUnit: FieldFrequencyUnit.Week, frequencyEvery: 2});
    await render(model);

    q<HTMLButtonElement>('#fFrequencyOther')!.click();
    await settle();
    expect([model.frequencyUnit, model.frequencyEvery]).toEqual([FieldFrequencyUnit.Week, 2]);
    expect(q<HTMLInputElement>('#fFrequencyEvery')!.max).toBe('52');

    const unit = q<HTMLSelectElement>('#fFrequencyUnit')!;
    unit.selectedIndex = 2;
    unit.dispatchEvent(new Event('change'));
    const every = q<HTMLInputElement>('#fFrequencyEvery')!;
    every.value = '18';
    every.dispatchEvent(new Event('input'));
    await settle();

    expect([model.frequencyUnit, model.frequencyEvery]).toEqual([FieldFrequencyUnit.Month, 18]);
    expect(q<HTMLInputElement>('#fFrequencyEvery')!.max).toBe('24');
    expect(q('#fFrequencyDailyWarning')).toBeNull();
  });

  it('closes the N row when a preset is chosen', async () => {
    const model = field({frequencyUnit: FieldFrequencyUnit.Day, frequencyEvery: 3});
    await render(model);

    const select = q<HTMLSelectElement>('#fFrequency')!;
    select.selectedIndex = 0;
    select.dispatchEvent(new Event('change'));
    await settle();

    expect([model.frequencyUnit, model.frequencyEvery]).toEqual([null, null]);
    expect(q('#fFrequencyCustom')).toBeNull();
    expect(q('#fFrequencyDailyWarning')).toBeNull();
  });

  it('offers no "Andet …" when read-only', async () => {
    await render(field(), true);

    expect(q('#fFrequencyOther')).toBeNull();
  });
});
