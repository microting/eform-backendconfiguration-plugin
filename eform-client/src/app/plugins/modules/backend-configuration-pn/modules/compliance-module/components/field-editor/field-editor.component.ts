import {Component, EventEmitter, Injector, Input, Output, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIconButton} from '@angular/material/button';
import {MatCheckbox} from '@angular/material/checkbox';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslatePipe} from '@ngx-translate/core';
import {EformFieldTypesEnum} from 'src/app/common/const';
import {Observable} from 'rxjs';
import {
  CUSTOM_FREQUENCY_UNITS,
  FREQUENCY_NOT_ALLOWED,
  FREQUENCY_OPTIONS,
  customFrequencyUnitOf,
  frequencyOptionOf,
  isCustomFrequency,
  isFrequencyAllowed,
} from '../../consts/frequency-options';
import {
  ComplianceFieldModel,
  ComplianceFieldTextModel,
  ComplianceOptionModel,
  ComplianceOptionTextModel,
  FieldFrequencyUnit,
} from '../../models/compliance-templates.models';
import {complianceErrorText, requireAnswer} from '../../services/compliance-errors';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {ComplianceFieldRulesComponent, RuleAnswer, WorkerTagOption, conditionsFor, ruleError} from '../field-rules/field-rules.component';

/**
 * The field types the editor offers, in its order (ComplianceTemplateValidator.OfferedFieldTypes): the eight of part 1,
 * then Signature, ShowPdf (a SOP) and None (an info text).
 */
export const COMPLIANCE_FIELD_TYPES: string[] = [
  EformFieldTypesEnum.Text,
  EformFieldTypesEnum.Number,
  EformFieldTypesEnum.CheckBox,
  EformFieldTypesEnum.SingleSelect,
  EformFieldTypesEnum.MultiSelect,
  EformFieldTypesEnum.Date,
  EformFieldTypesEnum.Comment,
  EformFieldTypesEnum.Picture,
  EformFieldTypesEnum.Signature,
  EformFieldTypesEnum.ShowPdf,
  EformFieldTypesEnum.None,
].map(type => EformFieldTypesEnum[type]);

export const FIELD_TYPE_LABELS: Record<string, string> = {
  Text: 'Compliance module: Text',
  Number: 'Compliance module: Number',
  CheckBox: 'Compliance module: Checkpoint',
  SingleSelect: 'Compliance module: Single choice',
  MultiSelect: 'Compliance module: Multiple choice',
  Date: 'Date',
  Comment: 'Compliance module: Comment',
  Picture: 'Compliance module: Picture',
  Signature: 'Compliance module: Signature',
  ShowPdf: 'Compliance module: SOP (PDF)',
  None: 'Compliance module: Info text',
};

export const LIMIT_NOT_A_NUMBER = 'Compliance module: Min and max must be numbers';
export const MIN_ABOVE_MAX = 'Compliance module: Min must not be above max';

/** The largest SOP the server takes (ComplianceTemplateSopService.MaxBytes). */
export const SOP_MAX_BYTES = 20 * 1024 * 1024;
export const SOP_FILE_ERROR = 'Compliance module: Only PDF files of at most 20 MB';

/** How long an opened SOP's blob URL lives, so the new tab can read it before it is revoked. */
const SOP_URL_LIFETIME_MS = 60_000;

const SHOW_PDF = 'ShowPdf';
const INFO_TEXT = 'None';

const LIMIT_PATTERN = /^[-+]?(\d+\.?\d*|\.\d+)$/;

export function hasOptions(fieldType: string): boolean {
  return fieldType === 'SingleSelect' || fieldType === 'MultiSelect';
}

/** ShowPdf and an info text are shown to the worker, never answered, so never required (ComplianceTemplateValidator). */
export function isAnswerable(fieldType: string): boolean {
  return fieldType !== SHOW_PDF && fieldType !== INFO_TEXT;
}

/** A file the server would take as a SOP: a PDF of at most 20 MB (the server also checks that it starts with %PDF-). */
export function isSopFile(file: File): boolean {
  const pdf = file.type === 'application/pdf' || /\.pdf$/i.test(file.name);
  return pdf && file.size > 0 && file.size <= SOP_MAX_BYTES;
}

/** The template has a live Picture field shown "Altid", which a "Kræv foto" rule needs to be met in every round. */
export function hasPictureFieldShownAlways(fields: ComplianceFieldModel[]): boolean {
  return fields.some(f => f.fieldType === 'Picture' && !f.retired && f.frequencyUnit == null);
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
  if (!isFrequencyAllowed(field.frequencyUnit, field.frequencyEvery)) {
    errors.push(FREQUENCY_NOT_ALLOWED);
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
 * A ShowPdf field ("SOP (PDF)") has its PDF attached, opened and removed here, straight through the SOP routes, once
 * the field is saved. The service is looked up only then, so the editor needs no HTTP stack until a PDF is handled.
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
  /** The template the field belongs to; the SOP routes need it. */
  @Input() templateId: number | null = null;
  /** The template has a live Picture field shown "Altid" (hasPictureFieldShownAlways); else "Kræv foto" is warned about. */
  @Input() photoFieldAlways = true;
  /** The worker tags a follow-up rule can be given to. */
  @Input() workerTags: WorkerTagOption[] = [];
  /** The template is a Logbook: no "Vis feltet" (every field is always shown) and no "Send påmindelse". */
  @Input() logbook = false;

  @Output() remove = new EventEmitter<void>();
  /** A PDF was attached or removed: the saved form changed, so the preview is stale. */
  @Output() sopChange = new EventEmitter<void>();

  private injector = inject(Injector);

  /** The SOP call running. */
  sopBusy = false;
  /** Why the last SOP call or chosen file was refused. */
  sopError: string | null = null;

  readonly fieldTypes = COMPLIANCE_FIELD_TYPES;
  readonly fieldTypeLabels = FIELD_TYPE_LABELS;
  readonly frequencyOptions = FREQUENCY_OPTIONS;
  readonly customFrequencyUnits = CUSTOM_FREQUENCY_UNITS;

  /** "Andet …" was chosen; it also shows by itself for a value outside the list. */
  private customFrequencyChosen = false;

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

  get answerable(): boolean {
    return isAnswerable(this.field.fieldType);
  }

  get isSop(): boolean {
    return this.field.fieldType === SHOW_PDF;
  }

  get isInfo(): boolean {
    return this.field.fieldType === INFO_TEXT;
  }

  /** A PDF can be attached once the field is saved: the SOP routes name it by its id. */
  get sopSaved(): boolean {
    return this.sopTarget() !== null;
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
    this.customFrequencyChosen = false;
  }

  /** "Andet …": every N days, weeks or months. */
  get showCustomFrequency(): boolean {
    return this.customFrequencyChosen || isCustomFrequency(this.field.frequencyUnit, this.field.frequencyEvery);
  }

  /** The highest N for the chosen unit. */
  get customFrequencyMax(): number {
    return customFrequencyUnitOf(this.field.frequencyUnit)?.max ?? 1;
  }

  /** "Hver N. dag" makes the whole control daily, unless another field is shown more often. */
  get showsEveryNDays(): boolean {
    return this.field.frequencyUnit === FieldFrequencyUnit.Day;
  }

  /** Opens "Andet …" on the field's own unit and N; from a value of the list it starts at every day. */
  openCustomFrequency(): void {
    this.customFrequencyChosen = true;
    if (!customFrequencyUnitOf(this.field.frequencyUnit)) {
      this.field.frequencyUnit = CUSTOM_FREQUENCY_UNITS[0].unit;
      this.field.frequencyEvery = 1;
    }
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
    if (!isAnswerable(fieldType)) {
      this.field.required = false;
    }
  }

  /** "Vælg PDF": a PDF of at most 20 MB is attached; any other file is refused here, before anything is sent. */
  onSopChosen(input: HTMLInputElement): void {
    const file = input.files?.[0];
    input.value = '';
    const target = this.sopTarget();
    if (!file || !target || this.sopBusy) {
      return;
    }
    if (!isSopFile(file)) {
      this.sopError = SOP_FILE_ERROR;
      return;
    }
    this.runSop(service => service.uploadSop(target.templateId, target.fieldId, file), result => {
      this.field.sop = result.model ?? null;
    });
  }

  /** "Fjern PDF". */
  removeSop(): void {
    const target = this.sopTarget();
    if (!target) {
      return;
    }
    this.runSop(service => service.deleteSop(target.templateId, target.fieldId), () => {
      this.field.sop = null;
    });
  }

  /**
   * Opens the attached PDF in a new tab (read with the bearer token). The tab is opened at once, inside the click, so
   * a popup blocker lets it through; it gets the PDF when the download arrives and is closed if the download fails.
   * Where no tab could be opened, the PDF is opened in a new tab when it arrives.
   */
  openSop(): void {
    const target = this.sopTarget();
    if (!target) {
      return;
    }
    const tab = window.open('', '_blank');
    this.sopError = null;
    this.templates().downloadSop(target.templateId, target.fieldId).subscribe({
      next: blob => {
        const url = URL.createObjectURL(blob);
        if (tab) {
          tab.location.href = url;
        } else {
          window.open(url, '_blank');
        }
        setTimeout(() => URL.revokeObjectURL(url), SOP_URL_LIFETIME_MS);
      },
      error: error => {
        tab?.close();
        this.sopError = complianceErrorText(error);
      },
    });
  }

  /** The ids the SOP routes take; null while the field or its template is unsaved. */
  private sopTarget(): {templateId: number; fieldId: number} | null {
    const fieldId = this.field.fieldId;
    return fieldId != null && this.templateId != null ? {templateId: this.templateId, fieldId} : null;
  }

  private runSop<T extends {success: boolean; message: string}>(
    call: (service: ComplianceTemplatesService) => Observable<T>, done: (result: T) => void): void {
    this.sopBusy = true;
    this.sopError = null;
    call(this.templates()).pipe(requireAnswer()).subscribe({
      next: result => {
        this.sopBusy = false;
        if (result?.success) {
          done(result);
          this.sopChange.emit();
        } else {
          this.sopError = complianceErrorText(result);
        }
      },
      error: error => {
        this.sopBusy = false;
        this.sopError = complianceErrorText(error);
      },
    });
  }

  private templates(): ComplianceTemplatesService {
    return this.injector.get(ComplianceTemplatesService);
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
