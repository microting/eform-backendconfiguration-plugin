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
import {
  ComplianceFieldRulesComponent,
  RULE_DAYS_ERROR,
  RULE_LIMIT_NUMBER_ERROR,
  RULE_TEXT_ERROR,
  conditionsFor,
  ruleError,
} from './field-rules.component';
import {formatActionValue, parseActionValue, readActionValueForEditing} from './rule-action-value';

const NO_LIMITS = {min: false, max: false};

describe('Rules 4c: limits of a rule\'s own and the task text', () => {
  let fixture: ComponentFixture<ComplianceFieldRulesComponent>;
  let rules: ComplianceFieldRuleModel[];

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [ComplianceFieldRulesComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  async function render(rule: ComplianceFieldRuleModel, readOnly = false): Promise<void> {
    rules = [rule];
    fixture = TestBed.createComponent(ComplianceFieldRulesComponent);
    fixture.componentRef.setInput('rules', rules);
    fixture.componentRef.setInput('fieldType', 'Number');
    fixture.componentRef.setInput('unit', '°C');
    fixture.componentRef.setInput('fieldLabel', 'Temperatur');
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

  async function type(selector: string, value: string): Promise<void> {
    const input = q<HTMLInputElement>(selector)!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await refresh();
  }

  async function choose(selector: string, text: string): Promise<void> {
    const select = q<HTMLSelectElement>(selector)!;
    select.selectedIndex = Array.from(select.options).findIndex(o => o.textContent!.trim() === text);
    select.dispatchEvent(new Event('change'));
    await refresh();
  }

  it('a Number offers Under, Højst, Over and Mindst after the 4b conditions', async () => {
    await render({condition: FieldRuleCondition.BelowMin, conditionValue: null,
      action: FieldRuleAction.RequirePhoto, actionValue: null});
    const options = Array.from(q<HTMLSelectElement>('#rCondition-0')!.options).map(o => o.textContent!.trim());
    expect(options).toHaveLength(7);
    expect(options.slice(3)).toEqual(['Under', 'Højst', 'Over', 'Mindst']);
    expect(conditionsFor('Text')).toEqual([]);
    expect(conditionsFor('CheckBox')).not.toContain(FieldRuleCondition.GreaterThan);
  });

  it('a limit condition shows the limit with the unit and writes it to the rule', async () => {
    await render({condition: FieldRuleCondition.BelowMin, conditionValue: null,
      action: FieldRuleAction.RequirePhoto, actionValue: null});
    expect(q('#rLimit-0')).toBeNull();

    await choose('#rCondition-0', 'Over');
    expect(q('label[for="rLimit-0"]')!.textContent!.trim()).toBe('Grænse (°C)');
    await type('#rLimit-0', '25,5');

    expect(rules[0]).toEqual({condition: FieldRuleCondition.GreaterThan, conditionValue: '25,5',
      action: FieldRuleAction.RequirePhoto, actionValue: null});

    await choose('#rCondition-0', 'Mindst');
    expect(rules[0].conditionValue).toBe('25,5');
    await choose('#rCondition-0', 'Over maks');
    expect(rules[0].condition).toBe(FieldRuleCondition.AboveMax);
    expect(rules[0].conditionValue).toBeNull();
  });

  it('a limit that is no number is flagged, as the server refuses it', () => {
    const rule = (conditionValue: string | null): ComplianceFieldRuleModel => ({
      condition: FieldRuleCondition.LessThan, conditionValue, action: FieldRuleAction.RequireComment, actionValue: null,
    });
    expect(ruleError(rule('5'), 'Number', [], NO_LIMITS)).toBeNull();
    expect(ruleError(rule('-2,5'), 'Number', [], NO_LIMITS)).toBeNull();
    expect(ruleError(rule(' 2.5 '), 'Number', [], NO_LIMITS)).toBeNull();
    for (const bad of [null, '', 'fem', '1e3', '2,']) {
      expect(ruleError(rule(bad), 'Number', [], NO_LIMITS)).toBe(RULE_LIMIT_NUMBER_ERROR);
    }
  });

  it('a rule made a follow-up carries the photos and comment; its task text has the label as placeholder', async () => {
    await render({condition: FieldRuleCondition.GreaterThan, conditionValue: '25',
      action: FieldRuleAction.RequirePhoto, actionValue: null});
    await choose('#rAction-0', 'Opret opfølgning');
    await type('#rDays-0', '3');
    expect(rules[0].actionValue).toBe('3;c=1');

    const text = q<HTMLInputElement>('#rText-0')!;
    expect(text.placeholder).toBe('Temperatur');
    expect(text.maxLength).toBe(200);
    await type('#rText-0', 'For høj temperatur; tjek ventil');
    expect(rules[0].actionValue).toBe('3;c=1;t=For høj temperatur; tjek ventil');
    await type('#rDays-0', '7');
    expect(rules[0].actionValue).toBe('7;c=1;t=For høj temperatur; tjek ventil');

    await type('#rText-0', '');
    expect(rules[0].actionValue).toBe('7;c=1');
  });

  it('a saved follow-up keeps its value; a reminder drops the follow-up options', async () => {
    await render({condition: FieldRuleCondition.GreaterThan, conditionValue: '25',
      action: FieldRuleAction.CreateFollowUp, actionValue: '7;g=12;u=1'});
    await type('#rDays-0', '5');
    expect(rules[0].actionValue).toBe('5;g=12;u=1');

    await type('#rText-0', 'Ret');
    await choose('#rAction-0', 'Send påmindelse');
    expect(rules[0].actionValue).toBe('5');
  });

  it('a task text of blanks only, too long or for a reminder is flagged', () => {
    const rule = (action: FieldRuleAction, actionValue: string): ComplianceFieldRuleModel => ({
      condition: FieldRuleCondition.GreaterThan, conditionValue: '25', action, actionValue,
    });
    expect(ruleError(rule(FieldRuleAction.CreateFollowUp, '7;c=1;t=Ret'), 'Number', [], NO_LIMITS)).toBeNull();
    expect(ruleError(rule(FieldRuleAction.CreateFollowUp, '7;t=   '), 'Number', [], NO_LIMITS)).toBe(RULE_TEXT_ERROR);
    expect(ruleError(rule(FieldRuleAction.CreateFollowUp, '7;t=' + 'x'.repeat(201)), 'Number', [], NO_LIMITS))
      .toBe(RULE_TEXT_ERROR);
    expect(ruleError(rule(FieldRuleAction.SendReminder, '3;c=1'), 'Number', [], NO_LIMITS)).toBe(RULE_DAYS_ERROR);
    expect(ruleError(rule(FieldRuleAction.SendReminder, '3;t=Ring'), 'Number', [], NO_LIMITS)).toBe(RULE_DAYS_ERROR);
  });

  it('the action value grammar mirrors the server: options in order, the text is the rest', () => {
    expect(parseActionValue('7;g=12;u=1;c=1;t=Ret ;u=1')).toEqual(
      {days: 7, workerTagId: 12, urgent: true, carriesEvidence: true, text: 'Ret ;u=1'});
    expect(parseActionValue('7;c=1;u=1')).toBeNull();
    expect(parseActionValue('7;t=a\nb')).toBeNull();
    expect(readActionValueForEditing('7;t=Ret ;u=1;c=1')).toEqual(
      {days: '7', workerTagId: null, urgent: false, carriesEvidence: false, text: 'Ret ;u=1;c=1'});
    expect(formatActionValue({days: 7, workerTagId: 12, urgent: true, carriesEvidence: true, text: 'Ret'}))
      .toBe('7;g=12;u=1;c=1;t=Ret');
  });
});
