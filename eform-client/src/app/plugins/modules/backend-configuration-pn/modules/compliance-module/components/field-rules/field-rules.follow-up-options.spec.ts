import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  ComplianceFieldRuleModel,
  FieldRuleAction,
  FieldRuleCondition,
} from '../../models/compliance-templates.models';
import {ComplianceFieldRulesComponent, RULE_DAYS_ERROR, ruleError} from './field-rules.component';
import {formatActionValue, parseActionValue} from './rule-action-value';

describe('Follow-up options (Gruppe and Haster)', () => {
  let fixture: ComponentFixture<ComplianceFieldRulesComponent>;
  let rules: ComplianceFieldRuleModel[];

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [ComplianceFieldRulesComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  async function render(action: FieldRuleAction, actionValue: string | null, readOnly = false): Promise<void> {
    rules = [{condition: FieldRuleCondition.Equals, conditionValue: '1', action, actionValue}];
    fixture = TestBed.createComponent(ComplianceFieldRulesComponent);
    fixture.componentRef.setInput('rules', rules);
    fixture.componentRef.setInput('fieldType', 'SingleSelect');
    fixture.componentRef.setInput('options', [{key: '1', label: 'Rent'}]);
    fixture.componentRef.setInput('workerTags', [{id: 12, name: 'Renhold'}, {id: 13, name: 'Drift'}]);
    fixture.componentRef.setInput('readOnly', readOnly);
    fixture.componentRef.setInput('idPrefix', 'r');
    await refresh();
  }

  async function refresh(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);

  async function selectGroup(value: string): Promise<void> {
    const select = q<HTMLSelectElement>('#rGroup-0')!;
    select.selectedIndex = Array.from(select.options).findIndex(o => o.textContent!.trim() === value);
    select.dispatchEvent(new Event('change'));
    await refresh();
  }

  async function setDays(value: string): Promise<void> {
    const input = q<HTMLInputElement>('#rDays-0')!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await refresh();
  }

  async function tickUrgent(): Promise<void> {
    q<HTMLInputElement>('#rUrgent-0 input')!.click();
    await refresh();
  }

  it('shows Gruppe and Haster only for opret opfølgning, and stores "7", "7;g=12", "7;u=1" and "7;g=12;u=1" as chosen', async () => {
    await render(FieldRuleAction.SendReminder, '7');
    expect(q('#rGroup-0')).toBeNull();
    expect(q('#rUrgent-0')).toBeNull();
    await render(FieldRuleAction.RequireComment, null);
    expect(q('#rGroup-0')).toBeNull();
    expect(q('#rUrgent-0')).toBeNull();

    await render(FieldRuleAction.CreateFollowUp, null);
    expect(q('#rGroup-0')).not.toBeNull();
    expect(q('#rUrgent-0')).not.toBeNull();
    expect(Array.from(q<HTMLSelectElement>('#rGroup-0')!.options).map(o => o.textContent!.trim()))
      .toEqual(['Ingen gruppe (til fordeling)', 'Renhold', 'Drift']);

    await setDays('7');
    expect(rules[0].actionValue).toBe('7');
    await selectGroup('Renhold');
    expect(rules[0].actionValue).toBe('7;g=12');
    await tickUrgent();
    expect(rules[0].actionValue).toBe('7;g=12;u=1');
    await selectGroup('Ingen gruppe (til fordeling)');
    expect(rules[0].actionValue).toBe('7;u=1');
    await tickUrgent();
    expect(rules[0].actionValue).toBe('7');
    await selectGroup('Drift');
    await setDays('9');
    expect(rules[0].actionValue).toBe('9;g=13');
  });

  it('reads "7;g=12;u=1" back into the inputs, accepts it in ruleError, and refuses "7;u=0" and a group on send påmindelse', async () => {
    await render(FieldRuleAction.CreateFollowUp, '7;g=12;u=1');
    expect(q<HTMLInputElement>('#rDays-0')!.value).toBe('7');
    expect(q<HTMLSelectElement>('#rGroup-0')!.selectedOptions[0].textContent!.trim()).toBe('Renhold');
    expect(q<HTMLInputElement>('#rUrgent-0 input')!.checked).toBe(true);

    const limits = {min: false, max: false};
    const rule = (action: FieldRuleAction, actionValue: string): ComplianceFieldRuleModel =>
      ({condition: FieldRuleCondition.Equals, conditionValue: '1', action, actionValue});
    const check = (action: FieldRuleAction, value: string) => ruleError(rule(action, value), 'SingleSelect', ['1'], limits);
    for (const ok of ['7', '7;g=12', '7;u=1', '7;g=12;u=1', '007;g=012']) {
      expect(check(FieldRuleAction.CreateFollowUp, ok), ok).toBeNull();
    }
    for (const bad of ['7;u=0', '7;u=1;g=12', '7;g=0', '7;g=', '7;', '0;g=12', '366;u=1', '7;g=12;u=1;', '7;g=99999999999']) {
      expect(check(FieldRuleAction.CreateFollowUp, bad), bad).toBe(RULE_DAYS_ERROR);
    }
    expect(check(FieldRuleAction.SendReminder, '7')).toBeNull();
    expect(check(FieldRuleAction.SendReminder, '7;g=12')).toBe(RULE_DAYS_ERROR);
    expect(check(FieldRuleAction.SendReminder, '7;u=1')).toBe(RULE_DAYS_ERROR);
  });

  it('keeps the options when the days are cleared and flags the days', async () => {
    await render(FieldRuleAction.CreateFollowUp, '7;g=12;u=1');
    await setDays('');
    expect(rules[0].actionValue).toBe(';g=12;u=1');
    expect(q<HTMLInputElement>('#rDays-0')!.value).toBe('');
    expect(ruleError(rules[0], 'SingleSelect', ['1'], {min: false, max: false})).toBe(RULE_DAYS_ERROR);
    await setDays('5');
    expect(rules[0].actionValue).toBe('5;g=12;u=1');
  });

  it('drops the group and urgency when the rule becomes send påmindelse', async () => {
    await render(FieldRuleAction.CreateFollowUp, '7;g=12;u=1');
    const select = q<HTMLSelectElement>('#rAction-0')!;
    select.selectedIndex = 3;
    select.dispatchEvent(new Event('change'));
    await refresh();
    expect(rules[0].action).toBe(FieldRuleAction.SendReminder);
    expect(rules[0].actionValue).toBe('7');
  });

  it('shows Haster read-only and no Gruppe in a locked template', async () => {
    await render(FieldRuleAction.CreateFollowUp, '7;g=12;u=1', true);
    expect(q('#rGroup-0')).toBeNull();
    expect(q<HTMLInputElement>('#rUrgent-0 input')!.disabled).toBe(true);
    expect(q<HTMLInputElement>('#rUrgent-0 input')!.checked).toBe(true);
  });

  it('parses and formats like the server', () => {
    expect(parseActionValue('7;g=12;u=1')).toEqual({days: 7, workerTagId: 12, urgent: true});
    expect(parseActionValue('7')).toEqual({days: 7, workerTagId: null, urgent: false});
    expect(parseActionValue('7 ')).toBeNull();
    expect(formatActionValue({days: 7, workerTagId: null, urgent: false})).toBe('7');
    expect(formatActionValue({days: 7, workerTagId: 12, urgent: true})).toBe('7;g=12;u=1');
  });
});
