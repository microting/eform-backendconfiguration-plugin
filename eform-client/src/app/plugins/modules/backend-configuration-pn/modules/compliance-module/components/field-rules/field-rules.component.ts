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
  RULE_MIN_DAYS,
  formatActionValue,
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
};

export const RULE_ACTIONS: {action: FieldRuleAction; label: string}[] = [
  {action: FieldRuleAction.RequirePhoto, label: 'Compliance module: Require a photo'},
  {action: FieldRuleAction.RequireComment, label: 'Compliance module: Require a comment'},
  {action: FieldRuleAction.CreateFollowUp, label: 'Compliance module: Create a follow-up'},
  {action: FieldRuleAction.SendReminder, label: 'Compliance module: Send a reminder'},
];

export const RULE_DAYS_ERROR = 'Compliance module: Enter a number of days from 1 to 365';
export const RULE_ANSWER_ERROR = 'Compliance module: Choose the answer the condition tests';
export const RULE_LIMIT_ERROR = 'Compliance module: The condition needs the limit it tests';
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

/** The conditions a field type offers (ComplianceTemplateValidator): answers on CheckBox and selects, limits on Number. */
export function conditionsFor(fieldType: string): FieldRuleCondition[] {
  if (ANSWER_FIELD_TYPES.includes(fieldType)) {
    return [FieldRuleCondition.Equals, FieldRuleCondition.NotEquals];
  }
  if (fieldType === 'Number') {
    return [FieldRuleCondition.BelowMin, FieldRuleCondition.AboveMax, FieldRuleCondition.OutsideLimits];
  }
  return [];
}

export function conditionTestsAnswer(condition: FieldRuleCondition): boolean {
  return condition === FieldRuleCondition.Equals || condition === FieldRuleCondition.NotEquals;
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
  if (!conditionsFor(fieldType).includes(rule.condition)) {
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
  if (actionTakesDays(rule.action)) {
    const value = parseActionValue(rule.actionValue);
    if (!value) {
      return RULE_DAYS_ERROR;
    }
    if (rule.action === FieldRuleAction.SendReminder && (value.workerTagId != null || value.urgent)) {
      return RULE_DAYS_ERROR;
    }
  }
  return null;
}

/**
 * "Betingelser" of one field: "if the answer is X / is not X / is below the minimum / above the maximum / outside
 * the limits, then require a photo / a comment / create a follow-up or send a reminder in N days". Edits the rules
 * in place; the section is absent for a field type that offers no condition.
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

  /** A Logbook's field: "Send påmindelse" is not offered (a rule that has it still shows it, so it can be changed). */
  @Input() noReminder = false;

  readonly photoWarning = RULE_PHOTO_WARNING;

  readonly actions = RULE_ACTIONS;
  readonly actionsWithoutReminder = RULE_ACTIONS.filter(a => a.action !== FieldRuleAction.SendReminder);
  readonly minDays = RULE_MIN_DAYS;
  readonly maxDays = RULE_MAX_DAYS;

  /** The actions a rule may choose: all of them, or without "Send påmindelse" on a Logbook unless the rule has it. */
  actionsFor(rule: ComplianceFieldRuleModel): {action: FieldRuleAction; label: string}[] {
    return this.noReminder && rule.action !== FieldRuleAction.SendReminder ? this.actionsWithoutReminder : this.actions;
  }

  get conditions(): {condition: FieldRuleCondition; label: string}[] {
    return conditionsFor(this.fieldType).map(condition => ({condition, label: CONDITION_LABELS[condition]}));
  }

  get answers(): RuleAnswer[] {
    return this.fieldType === 'CheckBox' ? CHECKBOX_ANSWERS : this.options;
  }

  testsAnswer(rule: ComplianceFieldRuleModel): boolean {
    return conditionTestsAnswer(rule.condition);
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

  remove(index: number): void {
    this.rules.splice(index, 1);
  }

  onConditionChange(rule: ComplianceFieldRuleModel, condition: FieldRuleCondition): void {
    rule.condition = condition;
    rule.conditionValue = conditionTestsAnswer(condition) ? rule.conditionValue ?? this.answers[0]?.key ?? null : null;
  }

  onActionChange(rule: ComplianceFieldRuleModel, action: FieldRuleAction): void {
    rule.action = action;
    if (!actionTakesDays(action)) {
      rule.actionValue = null;
    } else if (action === FieldRuleAction.SendReminder) {
      // A reminder takes days only: drop a group and urgency chosen on a follow-up.
      rule.actionValue = this.compose(rule, {workerTagId: null, urgent: false});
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

  onDaysChange(rule: ComplianceFieldRuleModel, days: number | string | null): void {
    rule.actionValue = this.compose(rule, {days: String(days ?? '')});
  }
}
