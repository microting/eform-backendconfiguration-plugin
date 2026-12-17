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
import {RULE_DAYS_ERROR, ComplianceFieldRulesComponent, ruleError} from './field-rules.component';

describe('ComplianceFieldRulesComponent', () => {
  let fixture: ComponentFixture<ComplianceFieldRulesComponent>;
  let rules: ComplianceFieldRuleModel[];

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [ComplianceFieldRulesComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  async function render(fieldType: string): Promise<void> {
    rules = [];
    fixture = TestBed.createComponent(ComplianceFieldRulesComponent);
    fixture.componentRef.setInput('rules', rules);
    fixture.componentRef.setInput('fieldType', fieldType);
    fixture.componentRef.setInput('options', [{key: '1', label: 'Rent'}, {key: '2', label: 'Beskidt'}]);
    fixture.componentRef.setInput('idPrefix', 'r');
    detectChanges(fixture);
    await fixture.whenStable();
  }

  async function refresh(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const optionTexts = (selector: string): string[] =>
    Array.from(q<HTMLSelectElement>(selector)!.options).map(o => o.textContent!.trim());

  async function addRule(): Promise<void> {
    q<HTMLButtonElement>('#rAdd')!.click();
    await refresh();
  }

  async function chooseAction(index: number): Promise<void> {
    const select = q<HTMLSelectElement>('#rAction-0')!;
    select.selectedIndex = index;
    select.dispatchEvent(new Event('change'));
    await refresh();
  }

  it('offers "er"/"er ikke" only for CheckBox and select fields, and limit conditions only for Number', async () => {
    const expected: Record<string, string[] | null> = {
      CheckBox: ['er', 'er ikke'],
      SingleSelect: ['er', 'er ikke'],
      MultiSelect: ['er', 'er ikke'],
      Number: ['Under min', 'Over maks', 'Uden for grænserne'],
      Text: null,
      Date: null,
      Comment: null,
      Picture: null,
    };
    for (const [fieldType, conditions] of Object.entries(expected)) {
      await render(fieldType);
      if (conditions === null) {
        expect(q('#rs'), fieldType).toBeNull();
        expect(q('#rAdd'), fieldType).toBeNull();
      } else {
        expect(q('#rs')!.textContent, fieldType).toContain('Betingelser');
        await addRule();
        expect(optionTexts('#rCondition-0'), fieldType).toEqual(conditions);
        // An answer is asked for exactly when the condition tests one.
        expect(q('#rAnswer-0') !== null, fieldType).toBe(fieldType !== 'Number');
      }
      fixture.destroy();
    }
  });

  it('tests a CheckBox on checked / not checked and a select on its options', async () => {
    await render('CheckBox');
    await addRule();
    expect(optionTexts('#rAnswer-0')).toEqual(['afkrydset', 'ikke afkrydset']);
    expect(rules[0].conditionValue).toBe('checked');

    fixture.destroy();
    await render('SingleSelect');
    await addRule();
    expect(optionTexts('#rAnswer-0')).toEqual(['Rent', 'Beskidt']);
    expect(rules[0].conditionValue).toBe('1');
  });

  it('asks for days 1 to 365 for follow-up and reminder', async () => {
    await render('Number');
    await addRule();
    expect(optionTexts('#rAction-0')).toEqual(['Kræv foto', 'Kræv kommentar', 'Opret opfølgning', 'Send påmindelse']);

    const daysAsked: Record<number, boolean> = {0: false, 1: false, 2: true, 3: true};
    for (const [index, asked] of Object.entries(daysAsked)) {
      await chooseAction(Number(index));
      const days = q<HTMLInputElement>('#rDays-0');
      expect(days !== null, `action ${index}`).toBe(asked);
      if (days) {
        expect([days.min, days.max]).toEqual(['1', '365']);
      }
    }
    expect(rules[0].action).toBe(FieldRuleAction.SendReminder);

    const limits = {min: true, max: true};
    const rule = (actionValue: string | null): ComplianceFieldRuleModel =>
      ({condition: FieldRuleCondition.AboveMax, conditionValue: null, action: FieldRuleAction.CreateFollowUp, actionValue});
    expect(ruleError(rule(null), 'Number', [], limits)).toBe(RULE_DAYS_ERROR);
    expect(ruleError(rule('0'), 'Number', [], limits)).toBe(RULE_DAYS_ERROR);
    expect(ruleError(rule('366'), 'Number', [], limits)).toBe(RULE_DAYS_ERROR);
    expect(ruleError(rule('2.5'), 'Number', [], limits)).toBe(RULE_DAYS_ERROR);
    expect(ruleError(rule('1'), 'Number', [], limits)).toBeNull();
    expect(ruleError(rule('365'), 'Number', [], limits)).toBeNull();
  });

  it('clears the days when the action no longer takes them', async () => {
    await render('Number');
    await addRule();
    await chooseAction(2);
    const days = q<HTMLInputElement>('#rDays-0')!;
    days.value = '3';
    days.dispatchEvent(new Event('input'));
    expect(rules[0].actionValue).toBe('3');

    await chooseAction(0);
    expect(rules[0].actionValue).toBeNull();
  });
});
