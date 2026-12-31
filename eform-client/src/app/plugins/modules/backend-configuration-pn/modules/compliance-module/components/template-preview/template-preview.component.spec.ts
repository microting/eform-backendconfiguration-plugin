import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {CompliancePreviewFieldModel} from '../../models/compliance-templates.models';
import {CompliancePreviewComponent} from './template-preview.component';

function previewField(id: number, fieldType: string, overrides: Partial<CompliancePreviewFieldModel> = {}): CompliancePreviewFieldModel {
  return {
    id, label: `${fieldType} label`, description: '', fieldType, required: false, options: [],
    unitName: null, minValue: null, maxValue: null, decimalCount: null, displayLabel: `${fieldType} label`,
    ...overrides,
  };
}

describe('CompliancePreviewComponent', () => {
  let fixture: ComponentFixture<CompliancePreviewComponent>;

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [CompliancePreviewComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  function render(fields: CompliancePreviewFieldModel[]): void {
    fixture = TestBed.createComponent(CompliancePreviewComponent);
    fixture.componentRef.setInput('fields', fields);
    detectChanges(fixture);
  }

  const card = (id: number): HTMLElement => fixture.nativeElement.querySelector(`#compliancePreviewField-${id}`);
  const icons = (id: number): string[] =>
    Array.from(card(id).querySelectorAll('mat-icon')).map(i => i.textContent!.trim());

  it('draws the phone with a status bar and the checklist name as its title', () => {
    render([previewField(1, 'Text')]);
    fixture.componentRef.setInput('title', 'Fodersystem');
    detectChanges(fixture);

    expect(fixture.nativeElement.querySelector('.compliance-preview-phone__status').textContent).toContain('M6');
    expect(fixture.nativeElement.querySelector('#compliancePreviewTitle').textContent).toContain('Fodersystem');
  });

  it('draws a card for each of the eight types', () => {
    render([
      previewField(1, 'Text'),
      previewField(2, 'Number'),
      previewField(3, 'CheckBox'),
      previewField(4, 'SingleSelect', {options: ['Rent', 'Beskidt']}),
      previewField(5, 'MultiSelect', {options: ['Foder', 'Vand', 'Strøelse']}),
      previewField(6, 'Date'),
      previewField(7, 'Comment'),
      previewField(8, 'Picture'),
    ]);

    const cards = Array.from(fixture.nativeElement.querySelectorAll('#compliancePreview > .card')) as HTMLElement[];
    expect(cards.map(c => c.dataset['fieldType'])).toEqual(
      ['Text', 'Number', 'CheckBox', 'SingleSelect', 'MultiSelect', 'Date', 'Comment', 'Picture']);
    for (const c of cards) {
      expect(c.textContent).toContain(`${c.dataset['fieldType']} label`);
    }
    expect(card(1).querySelector('input')).not.toBeNull();
    expect(card(2).querySelector('input')).not.toBeNull();
    expect(icons(3)).toEqual(['check_box_outline_blank']);
    expect(icons(4)).toEqual(['radio_button_unchecked', 'radio_button_unchecked']);
    expect(card(4).textContent).toContain('Beskidt');
    expect(icons(5)).toEqual(Array(3).fill('check_box_outline_blank'));
    expect(icons(6)).toEqual(['calendar_today']);
    expect(card(7).querySelector('textarea')).not.toBeNull();
    expect(icons(8)).toEqual(['photo_camera']);
    expect(card(8).textContent).toContain('Tag et billede');
  });

  it('shows "Vandmåler aflæst (m³)" for a number with a unit', () => {
    render([previewField(2, 'Number', {
      label: 'Vandmåler aflæst', unitName: 'm³', minValue: '0', maxValue: '300',
      displayLabel: 'Vandmåler aflæst (m³)',
    })]);

    expect(card(2).querySelector('.compliance-preview-label')!.textContent!.trim()).toBe('Vandmåler aflæst (m³)');
  });

  it('marks a required field and says so when the template has no fields', () => {
    render([previewField(1, 'Text', {required: true})]);
    expect(card(1).querySelector('.compliance-preview-label')!.textContent!.trim()).toBe('Text label *');

    fixture.destroy();
    render([]);
    expect(fixture.nativeElement.querySelector('#compliancePreviewEmpty').textContent.trim())
      .toBe('Skabelonen har endnu ingen felter');
  });
});
