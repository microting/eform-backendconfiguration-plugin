import {Component, EventEmitter, Input, Output} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIconButton} from '@angular/material/button';
import {MatCheckbox} from '@angular/material/checkbox';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslatePipe} from '@ngx-translate/core';
import {EformFieldTypesEnum} from 'src/app/common/const';
import {FREQUENCY_OPTIONS, frequencyOptionOf} from '../../consts/frequency-options';
import {
  ComplianceFieldModel,
  ComplianceFieldTextModel,
  ComplianceOptionModel,
  ComplianceOptionTextModel,
} from '../../models/compliance-templates.models';
import {ComplianceFieldRulesComponent, RuleAnswer, conditionsFor, ruleError} from '../field-rules/field-rules.component';

/** The eight field types the app renders, in the order the editor offers them (ComplianceTemplateValidator). */
export const COMPLIANCE_FIELD_TYPES: string[] = [
  EformFieldTypesEnum.Text,
  EformFieldTypesEnum.Number,
  EformFieldTypesEnum.CheckBox,
  EformFieldTypesEnum.SingleSelect,
  EformFieldTypesEnum.MultiSelect,
  EformFieldTypesEnum.Date,
  EformFieldTypesEnum.Comment,
  EformFieldTypesEnum.Picture,
].map(type => EformFieldTypesEnum[type]);

export const FIELD_TYPE_LABELS: Record<string, string> = {
  Text: 'Compliance module: Text',
  Number: 'Compliance module: Number',
  CheckBox: 'Compliance module: Yes/No',
  SingleSelect: 'Compliance module: Single choice',
  MultiSelect: 'Compliance module: Multiple choice',
  Date: 'Date',
  Comment: 'Compliance module: Comment',
  Picture: 'Compliance module: Picture',
};

export const LIMIT_NOT_A_NUMBER = 'Compliance module: Min and max must be numbers';
export const MIN_ABOVE_MAX = 'Compliance module: Min must not be above max';

const LIMIT_PATTERN = /^[-+]?(\d+\.?\d*|\.\d+)$/;

export function hasOptions(fieldType: string): boolean {
  return fieldType === 'SingleSelect' || fieldType === 'MultiSelect';
}

/** A limit as the server stores it: trimmed, a decimal comma as a point ("2,5" is "2.5"), null when empty. */
export function normalizeLimit(value: string | number | null | undefined): string | null {
  const text = value == null ? '' : String(value).trim();
  return text ? text.replace(',', '.') : null;
}

/** The answers a condition on this field may test: the keys of its saved options. */
export function optionAnswers(field: ComplianceFieldModel, languageId: number, fallbackLanguageId: number): RuleAnswer[] {
  return field.options
    .filter(o => !!o.key)
    .map(o => ({key: o.key!, label: optionText(o, languageId, fallbackLanguageId) || o.key!}));
}

function optionText(option: ComplianceOptionModel, languageId: number, fallbackLanguageId: number): string {
  const text = (id: number) => option.texts.find(t => t.languageId === id)?.text;
  return text(languageId) || text(fallbackLanguageId) || '';
}

/** What the server would refuse in this field, as translation keys; empty when it would be accepted. */
export function fieldErrors(field: ComplianceFieldModel): string[] {
  const errors: string[] = [];
  let limits = {min: false, max: false};
  if (field.fieldType === 'Number') {
    const min = normalizeLimit(field.minValue);
    const max = normalizeLimit(field.maxValue);
    if ((min !== null && !LIMIT_PATTERN.test(min)) || (max !== null && !LIMIT_PATTERN.test(max))) {
      errors.push(LIMIT_NOT_A_NUMBER);
    } else if (min !== null && max !== null && Number(min) > Number(max)) {
      errors.push(MIN_ABOVE_MAX);
    }
    limits = {min: min !== null, max: max !== null};
  }
  const answers = field.fieldType === 'CheckBox'
    ? ['checked', 'unchecked']
    : field.options.map(o => o.key).filter((k): k is string => !!k);
  for (const rule of field.rules) {
    const error = ruleError(rule, field.fieldType, answers, limits);
    if (error) {
      errors.push(error);
    }
  }
  return [...new Set(errors)];
}

/**
 * One field of a template: type, text and description in the chosen language, required, options, unit and limits
 * (Number), "Vis feltet" and "Betingelser". Edits the field in place. A stored field keeps its type (the server
 * refuses a change: ComplianceFieldTypeChanged); a retired field ("udgået") and a locked template are read-only.
 */
@Component({
  selector: 'app-compliance-field-editor',
  imports: [FormsModule, MatCheckbox, MatIcon, MatIconButton, MatTooltip, TranslatePipe, ComplianceFieldRulesComponent],
  templateUrl: './field-editor.component.html',
})
export class ComplianceFieldEditorComponent {
  @Input({required: true}) field!: ComplianceFieldModel;
  @Input({required: true}) languageId!: number;
  /** The language whose text stands in for a missing one (Danish). */
  @Input() fallbackLanguageId = 0;
  @Input() readOnly = false;
  /** Prefix of the element ids, unique per field. */
  @Input() idPrefix = 'complianceField';

  @Output() remove = new EventEmitter<void>();

  readonly fieldTypes = COMPLIANCE_FIELD_TYPES;
  readonly fieldTypeLabels = FIELD_TYPE_LABELS;
  readonly frequencyOptions = FREQUENCY_OPTIONS;

  get locked(): boolean {
    return this.readOnly || this.field.retired;
  }

  /** A stored field's type can not change. */
  get typeLocked(): boolean {
    return this.locked || this.field.fieldId != null;
  }

  get isNumber(): boolean {
    return this.field.fieldType === 'Number';
  }

  get hasOptions(): boolean {
    return hasOptions(this.field.fieldType);
  }

  get hasConditions(): boolean {
    return conditionsFor(this.field.fieldType).length > 0;
  }

  get answers(): RuleAnswer[] {
    return optionAnswers(this.field, this.languageId, this.fallbackLanguageId);
  }

  get errors(): string[] {
    return fieldErrors(this.field);
  }

  get frequencyIndex(): number {
    const option = frequencyOptionOf(this.field.frequencyUnit, this.field.frequencyEvery);
    return option ? FREQUENCY_OPTIONS.indexOf(option) : -1;
  }

  onFrequencyChange(index: number): void {
    const option = FREQUENCY_OPTIONS[index];
    this.field.frequencyUnit = option.unit;
    this.field.frequencyEvery = option.every;
  }

  /** A new field's type: values that belong to the old type only are dropped, and so are its conditions. */
  onTypeChange(fieldType: string): void {
    const keepsAnswers = hasOptions(this.field.fieldType) && hasOptions(fieldType);
    this.field.fieldType = fieldType;
    if (fieldType !== 'Number') {
      this.field.unitName = null;
      this.field.minValue = null;
      this.field.maxValue = null;
      this.field.decimalCount = null;
    }
    if (!hasOptions(fieldType)) {
      this.field.options = [];
    }
    if (!keepsAnswers) {
      this.field.rules = [];
    }
  }

  text(): ComplianceFieldTextModel {
    let text = this.field.texts.find(t => t.languageId === this.languageId);
    if (!text) {
      text = {languageId: this.languageId, label: '', description: ''};
      this.field.texts.push(text);
    }
    return text;
  }

  optionTextOf(option: ComplianceOptionModel): ComplianceOptionTextModel {
    let text = option.texts.find(t => t.languageId === this.languageId);
    if (!text) {
      text = {languageId: this.languageId, text: ''};
      option.texts.push(text);
    }
    return text;
  }

  addOption(): void {
    this.field.options.push({fieldOptionId: null, key: null, texts: [{languageId: this.languageId, text: ''}]});
  }

  removeOption(index: number): void {
    const [removed] = this.field.options.splice(index, 1);
    if (removed?.key) {
      this.field.rules = this.field.rules.filter(rule => rule.conditionValue !== removed.key);
    }
  }
}
