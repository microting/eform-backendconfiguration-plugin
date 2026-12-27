import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceFieldModel, ControlTemplateType, FieldRuleAction, FieldRuleCondition} from '../../models/compliance-templates.models';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {ComplianceTemplateTypeDialogComponent, TemplateTypeDialogData} from './template-type-dialog.component';

function field(label: string, actions: FieldRuleAction[] = []): ComplianceFieldModel {
  return {
    fieldId: 1, fieldKey: 'k', fieldType: 'CheckBox', required: false, displayIndex: 0,
    texts: [{languageId: 1, label, description: ''}], options: [], unitName: null, minValue: null, maxValue: null,
    decimalCount: null, frequencyUnit: null, frequencyEvery: null, retired: false,
    rules: actions.map(action => ({condition: FieldRuleCondition.Equals, conditionValue: 'checked', action, actionValue: '7'})),
  };
}

describe('ComplianceTemplateTypeDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceTemplateTypeDialogComponent>;
  let close: ReturnType<typeof vi.fn>;
  let getTemplate: ReturnType<typeof vi.fn>;

  function render(data: TemplateTypeDialogData, fields: ComplianceFieldModel[] = []): void {
    close = vi.fn();
    getTemplate = vi.fn(() => of({success: true, message: '', model: {fields}}));
    TestBed.configureTestingModule({
      imports: [ComplianceTemplateTypeDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MAT_DIALOG_DATA, useValue: data},
        {provide: MatDialogRef, useValue: {close}},
        {provide: ComplianceTemplatesService, useValue: {getTemplate}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceTemplateTypeDialogComponent);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string): string => q(selector)!.textContent!.replace(/\s+/g, ' ').trim();
  const card = (type: ControlTemplateType) => q<HTMLButtonElement>(`#complianceTypeCard-${type}`)!;

  it('asks which type a new checklist is, with the two cards and no eBoard card', () => {
    render({mode: 'create'});

    expect(text('#complianceTypeDialogTitle')).toBe('Hvilken type tjekliste?');
    expect(text(`#complianceTypeCard-${ControlTemplateType.ScheduledControl}`)).toContain(
      'Udføres med faste frister. Planlægges pr. ejendom og vises i Egenkontrol og Rapporter.');
    expect(text(`#complianceTypeCard-${ControlTemplateType.Logbook}`)).toContain(
      'Udfyldes ved behov via + i appen, når noget sker. Ingen frekvens.');
    expect(q(`#complianceTypeCard-${ControlTemplateType.BoardTask}`)).toBeNull();
    expect(getTemplate).not.toHaveBeenCalled();

    card(ControlTemplateType.Logbook).click();
    expect(close).toHaveBeenCalledWith(ControlTemplateType.Logbook);
  });

  it('copies: reads the fields, titles the source and disables Logbog for a field that sends a reminder', () => {
    render({mode: 'copy', name: 'Vandsystem', templateId: 7},
      [field('Drikkenipler virker', [FieldRuleAction.SendReminder]), field('Ingen utætheder')]);

    expect(getTemplate).toHaveBeenCalledWith(7);
    expect(text('#complianceTypeDialogTitle')).toBe('Kopiér "Vandsystem" som …');
    expect(text('#complianceTypeDialogLead')).toBe('Kopien er en ny skabelon. Originalen røres ikke.');
    expect(card(ControlTemplateType.Logbook).disabled).toBe(true);
    expect(text(`#complianceTypeCardReason-${ControlTemplateType.Logbook}`)).toBe(
      'En logbog kan ikke sende påmindelser. Fjern påmindelsen fra: Drikkenipler virker');
    expect(card(ControlTemplateType.ScheduledControl).disabled).toBe(false);

    card(ControlTemplateType.Logbook).click();
    expect(close).not.toHaveBeenCalled();
    card(ControlTemplateType.ScheduledControl).click();
    expect(close).toHaveBeenCalledWith(ControlTemplateType.ScheduledControl);
  });

  it('switches: the current type is not offered again', () => {
    render({mode: 'switch', currentType: ControlTemplateType.ScheduledControl, fields: [field('Felt', [FieldRuleAction.CreateFollowUp])]});

    expect(text('#complianceTypeDialogTitle')).toBe('Skift type');
    expect(card(ControlTemplateType.ScheduledControl).disabled).toBe(true);
    expect(text(`#complianceTypeCardReason-${ControlTemplateType.ScheduledControl}`)).toBe('Det er den nuværende type.');
    expect(card(ControlTemplateType.Logbook).disabled).toBe(false);
    expect(getTemplate).not.toHaveBeenCalled();
  });

  it('closes with nothing on Annullér', () => {
    render({mode: 'create'});

    q<HTMLButtonElement>('#complianceTypeDialogCancel')!.click();
    expect(close).toHaveBeenCalledWith();
  });
});
