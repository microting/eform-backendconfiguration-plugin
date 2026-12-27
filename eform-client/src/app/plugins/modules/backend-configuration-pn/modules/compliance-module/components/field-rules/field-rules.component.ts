import {Component, Input} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIconButton} from '@angular/material/button';
import {MatCheckbox} from '@angular/material/checkbox';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslatePipe} from '@ngx-translate/core';
import {
  CHECKBOX_CHECKED,
  CHECKBOX_UNCHECKED,
  ComplianceFieldRuleModel,
  FieldRuleAction,
  FieldRuleCondition,
} from '../../models/compliance-templates.models';
import {
  ActionValueDraft,
  RULE_MAX_DAYS,
  RULE_MAX_TEXT_LENGTH,
  RULE_MIN_DAYS,
  formatActionValue,
  isValidRuleText,
  parseActionValue,
  readActionValueForEditing,
} from './rule-action-value';

export {RULE_MAX_DAYS, RULE_MIN_DAYS};

/** The field types whose answer a condition can test with "er" / "er ikke". */
const ANSWER_FIELD_TYPES = ['CheckBox', 'SingleSelect', 'MultiSelect'];

const CONDITION_LABELS: Record<FieldRuleCondition, string> = {
  [FieldRuleCondition.Equals]: 'Compliance module: is',
  [FieldRuleCondition.NotEquals]: 'Compliance module: is not',
  [FieldRuleCondition.BelowMin]: 'Compliance module: Below min',
  [FieldRuleCondition.AboveMax]: 'Compliance module: Above max',
  [FieldRuleCondition.OutsideLimits]: 'Compliance module: Outside the limits',
  [FieldRuleCondition.LessThan]: 'Compliance module: Under',
  [FieldRuleCondition.LessOrEqual]: 'Compliance module: At most',
  [FieldRuleCondition.GreaterThan]: 'Compliance module: Over',
  [FieldRuleCondition.GreaterOrEqual]: 'Compliance module: At least',
};

/** The conditions that test the answer against the rule's own limit, in the editor's order. */
const LIMIT_CONDITIONS = [
  FieldRuleCondition.LessThan,
  FieldRuleCondition.LessOrEqual,
  FieldRuleCondition.GreaterThan,
  FieldRuleCondition.GreaterOrEqual,
];

export const RULE_ACTIONS: {action: FieldRuleAction; label: string}[] = [
  {action: FieldRuleAction.RequirePhoto, label: 'Compliance module: Require a photo'},
  {action: FieldRuleAction.RequireComment, label: 'Compliance module: Require a comment'},
  {action: FieldRuleAction.CreateFollowUp, label: 'Compliance module: Create a follow-up'},
  {action: FieldRuleAction.SendReminder, label: 'Compliance module: Send a reminder'},
];

export const RULE_DAYS_ERROR = 'Compliance module: Enter a number of days from 1 to 365';
export const RULE_ANSWER_ERROR = 'Compliance module: Choose the answer the condition tests';
export const RULE_LIMIT_ERROR = 'Compliance module: The condition needs the limit it tests';
export const RULE_LIMIT_NUMBER_ERROR = 'Compliance module: The limit must be a number';
export const RULE_TEXT_ERROR = 'Compliance module: The task text must be 1 to 200 characters on one line';
/** Shown under "Kræv foto" when the template has no Picture field shown "Altid". A warning only: it never blocks "Gem". */
export const RULE_PHOTO_WARNING =
  'Compliance module: Require a photo works only when the template has a picture field shown Always';

/** A worker tag a follow-up can be given to. */
export interface WorkerTagOption {
  id: number;
  name: string;
}

/** A condition answer: an option key, or checked/unchecked for a CheckBox. */
export interface RuleAnswer {
  key: string;
  /** Translation key or the option's own text. */
  label: string;
}

/**
 * The conditions "+ Betingelse" offers a field type (ComplianceTemplateValidator): answers on CheckBox and selects,
 * the field's min and max on Number. A Number's own limits come from "+ Grænse" ([limitConditionsFor]).
 */
export function conditionsFor(fieldType: string): FieldRuleCondition[] {
  if (ANSWER_FIELD_TYPES.includes(fieldType)) {
    return [FieldRuleCondition.Equals, FieldRuleCondition.NotEquals];
  }
  if (fieldType === 'Number') {
    return [FieldRuleCondition.BelowMin, FieldRuleCondition.AboveMax, FieldRuleCondition.OutsideLimits];
  }
  return [];
}

/** The limit conditions of a rule's own limit ("Grænseværdier", rules 4c): Number only. */
export function limitConditionsFor(fieldType: string): FieldRuleCondition[] {
  return fieldType === 'Number' ? LIMIT_CONDITIONS : [];
}

export function conditionTestsAnswer(condition: FieldRuleCondition): boolean {
  return condition === FieldRuleCondition.Equals || condition === FieldRuleCondition.NotEquals;
}

/** The condition compares the answer with the rule's own limit ("Under 5"). */
export function conditionTakesLimit(condition: FieldRuleCondition): boolean {
  return LIMIT_CONDITIONS.includes(condition);
}

/** A limit as the server reads it: an optional minus, digits, and a decimal part after "," or ".". */
export function isRuleLimit(value: string | null | undefined): boolean {
  return /^-?[0-9]+([.,][0-9]+)?$/.test((value ?? '').trim());
}

export function actionTakesDays(action: FieldRuleAction): boolean {
  return action === FieldRuleAction.CreateFollowUp || action === FieldRuleAction.SendReminder;
}

export const CHECKBOX_ANSWERS: RuleAnswer[] = [
  {key: CHECKBOX_CHECKED, label: 'Compliance module: checked'},
  {key: CHECKBOX_UNCHECKED, label: 'Compliance module: not checked'},
];

/**
 * What the server would refuse in a rule, as a translation key, or null. `limits` says which of min and max the
 * field has; `answers` are the keys a condition may test.
 */
export function ruleError(rule: ComplianceFieldRuleModel, fieldType: string, answers: string[],
                          limits: {min: boolean; max: boolean}): string | null {
  if (![...conditionsFor(fieldType), ...limitConditionsFor(fieldType)].includes(rule.condition)) {
    return 'Compliance module: The condition does not fit the field type';
  }
  if (conditionTestsAnswer(rule.condition) && !answers.includes(rule.conditionValue ?? '')) {
    return RULE_ANSWER_ERROR;
  }
  const limitSet = rule.condition === FieldRuleCondition.BelowMin ? limits.min
    : rule.condition === FieldRuleCondition.AboveMax ? limits.max
      : rule.condition === FieldRuleCondition.OutsideLimits ? limits.min || limits.max : true;
  if (!limitSet) {
    return RULE_LIMIT_ERROR;
  }
  if (conditionTakesLimit(rule.condition) && !isRuleLimit(rule.conditionValue)) {
    return RULE_LIMIT_NUMBER_ERROR;
  }
  if (actionTakesDays(rule.action)) {
    const draft = readActionValueForEditing(rule.actionValue);
    if (draft.text && !isValidRuleText(draft.text)) {
      return RULE_TEXT_ERROR;
    }
    const value = parseActionValue(rule.actionValue);
    if (!value) {
      return RULE_DAYS_ERROR;
    }
    if (rule.action === FieldRuleAction.SendReminder
      && (value.workerTagId != null || value.urgent || value.carriesEvidence || value.text !== undefined)) {
      return RULE_DAYS_ERROR;
    }
  }
  return null;
}

/**
 * "Betingelser" of one field: "if the answer is X / is not X / is below the minimum / above the maximum / outside
 * the limits / under, at most, over or at least a limit of its own, then require a photo / a comment / create a
 * follow-up (with its own task text) or send a reminder in N days". Edits the rules in place; the section is absent
 * for a field type that offers no condition. A follow-up may carry the round's photos and comment (";c=1"): ticked
 * when a limit row is made a follow-up, otherwise by the admin; a saved follow-up keeps what it has.
 */
@Component({
  selector: 'app-compliance-field-rules',
  imports: [FormsModule, MatCheckbox, MatIcon, MatIconButton, MatTooltip, TranslatePipe],
  templateUrl: './field-rules.component.html',
})
export class ComplianceFieldRulesComponent {
  @Input({required: true}) rules: ComplianceFieldRuleModel[] = [];
  @Input({required: true}) fieldType = '';
  /** The select options a condition may test (saved options only: a new one has no key yet). */
  @Input() options: RuleAnswer[] = [];
  @Input() readOnly = false;
  /** Prefix of the element ids, unique per field. */
  @Input() idPrefix = 'complianceRule';
  /** The template has a live Picture field shown "Altid"; without one a "Kræv foto" rule is warned about. */
  @Input() photoFieldAlways = true;

  /** The worker tags a follow-up can be given to ("Gruppe"). */
  @Input() workerTags: WorkerTagOption[] = [];

  /** A Number's unit, shown after a limit. */
  @Input() unit: string | null = null;

  /** The field's label: the default task text of a follow-up, shown as the placeholder. */
  @Input() fieldLabel = '';

  /** A Logbook's field: "Send påmindelse" is not offered (a rule that has it still shows it, so it can be changed). */
  @Input() noReminder = false;

  readonly photoWarning = RULE_PHOTO_WARNING;

  readonly actions = RULE_ACTIONS;
  readonly actionsWithoutReminder = RULE_ACTIONS.filter(a => a.action !== FieldRuleAction.SendReminder);
  readonly minDays = RULE_MIN_DAYS;
  readonly maxDays = RULE_MAX_DAYS;
  readonly maxTextLength = RULE_MAX_TEXT_LENGTH;

  /** The actions a rule may choose: all of them, or without "Send påmindelse" on a Logbook unless the rule has it. */
  actionsFor(rule: ComplianceFieldRuleModel): {action: FieldRuleAction; label: string}[] {
    return this.noReminder && rule.action !== FieldRuleAction.SendReminder ? this.actionsWithoutReminder : this.actions;
  }

  get conditions(): {condition: FieldRuleCondition; label: string}[] {
    return conditionsFor(this.fieldType).map(condition => ({condition, label: CONDITION_LABELS[condition]}));
  }

  get limitConditions(): {condition: FieldRuleCondition; label: string}[] {
    return limitConditionsFor(this.fieldType).map(condition => ({condition, label: CONDITION_LABELS[condition]}));
  }

  /** A row's condition list: a limit row offers the limit conditions, any other row today's. */
  conditionsOf(rule: ComplianceFieldRuleModel): {condition: FieldRuleCondition; label: string}[] {
    return conditionTakesLimit(rule.condition) ? this.limitConditions : this.conditions;
  }

  get answers(): RuleAnswer[] {
    return this.fieldType === 'CheckBox' ? CHECKBOX_ANSWERS : this.options;
  }

  testsAnswer(rule: ComplianceFieldRuleModel): boolean {
    return conditionTestsAnswer(rule.condition);
  }

  takesLimit(rule: ComplianceFieldRuleModel): boolean {
    return conditionTakesLimit(rule.condition);
  }

  takesDays(rule: ComplianceFieldRuleModel): boolean {
    return actionTakesDays(rule.action);
  }

  followsUp(rule: ComplianceFieldRuleModel): boolean {
    return rule.action === FieldRuleAction.CreateFollowUp;
  }

  daysText(rule: ComplianceFieldRuleModel): string {
    return readActionValueForEditing(rule.actionValue).days;
  }

  groupOf(rule: ComplianceFieldRuleModel): number | null {
    return readActionValueForEditing(rule.actionValue).workerTagId;
  }

  urgentOf(rule: ComplianceFieldRuleModel): boolean {
    return readActionValueForEditing(rule.actionValue).urgent;
  }

  evidenceOf(rule: ComplianceFieldRuleModel): boolean {
    return readActionValueForEditing(rule.actionValue).carriesEvidence;
  }

  onEvidenceChange(rule: ComplianceFieldRuleModel, carriesEvidence: boolean): void {
    rule.actionValue = this.compose(rule, {carriesEvidence});
  }

  textOf(rule: ComplianceFieldRuleModel): string {
    return readActionValueForEditing(rule.actionValue).text;
  }

  /** A saved group that is no longer in the list stays selectable so it is not dropped silently. */
  groupMissing(rule: ComplianceFieldRuleModel): boolean {
    const id = this.groupOf(rule);
    return id != null && !this.workerTags.some(t => t.id === id);
  }

  warnsPhoto(rule: ComplianceFieldRuleModel): boolean {
    return rule.action === FieldRuleAction.RequirePhoto && !this.photoFieldAlways;
  }

  add(): void {
    const condition = conditionsFor(this.fieldType)[0];
    this.rules.push({
      condition,
      conditionValue: conditionTestsAnswer(condition) ? this.answers[0]?.key ?? null : null,
      action: FieldRuleAction.RequireComment,
      actionValue: null,
    });
  }

  /** "+ Grænse": a rule on a limit of its own, "Over …" until changed. */
  addLimit(): void {
    this.rules.push({
      condition: FieldRuleCondition.GreaterThan,
      conditionValue: null,
      action: FieldRuleAction.RequireComment,
      actionValue: null,
    });
  }

  remove(index: number): void {
    this.rules.splice(index, 1);
  }

  onConditionChange(rule: ComplianceFieldRuleModel, condition: FieldRuleCondition): void {
    rule.condition = condition;
    if (conditionTestsAnswer(condition)) {
      rule.conditionValue = rule.conditionValue ?? this.answers[0]?.key ?? null;
    } else if (!conditionTakesLimit(condition) || !isRuleLimit(rule.conditionValue)) {
      // A limit is kept when another limit condition is chosen ("Over 25" → "Mindst 25").
      rule.conditionValue = null;
    }
  }

  onActionChange(rule: ComplianceFieldRuleModel, action: FieldRuleAction): void {
    rule.action = action;
    if (!actionTakesDays(action)) {
      rule.actionValue = null;
    } else if (action === FieldRuleAction.SendReminder) {
      // A reminder takes days only: drop what was chosen on a follow-up.
      rule.actionValue = this.compose(rule, {workerTagId: null, urgent: false, carriesEvidence: false, text: ''});
    } else if (conditionTakesLimit(rule.condition)) {
      // A limit made a follow-up carries the round's photos and comment, as Skallen's "Grænseværdier" do; any
      // other follow-up keeps today's value until the admin ticks it.
      rule.actionValue = this.compose(rule, {carriesEvidence: true});
    }
  }

  private compose(rule: ComplianceFieldRuleModel, change: Partial<ActionValueDraft & {days: string}>): string | null {
    const value = formatActionValue({...readActionValueForEditing(rule.actionValue), ...change});
    return value === '' ? null : value;
  }

  onGroupChange(rule: ComplianceFieldRuleModel, workerTagId: number | null): void {
    rule.actionValue = this.compose(rule, {workerTagId});
  }

  onUrgentChange(rule: ComplianceFieldRuleModel, urgent: boolean): void {
    rule.actionValue = this.compose(rule, {urgent});
  }

  onTextChange(rule: ComplianceFieldRuleModel, text: string | null): void {
    rule.actionValue = this.compose(rule, {text: text ?? ''});
  }

  onDaysChange(rule: ComplianceFieldRuleModel, days: number | string | null): void {
    rule.actionValue = this.compose(rule, {days: String(days ?? '')});
  }
}
