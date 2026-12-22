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

describe('CompliancePreviewComponent (part 4: Signature, SOP and info text)', () => {
  let fixture: ComponentFixture<CompliancePreviewComponent>;

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [CompliancePreviewComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  const card = (id: number): HTMLElement => fixture.nativeElement.querySelector(`#compliancePreviewField-${id}`);
  const icons = (id: number): string[] =>
    Array.from(card(id).querySelectorAll('mat-icon')).map(i => i.textContent!.trim());

  it('previews a signature box, an SOP button and an info card', () => {
    fixture = TestBed.createComponent(CompliancePreviewComponent);
    fixture.componentRef.setInput('fields', [
      previewField(1, 'Signature', {label: 'Kontrolleret af', displayLabel: 'Kontrolleret af', required: true}),
      previewField(2, 'ShowPdf', {label: 'Rengøringsvejledning', displayLabel: 'Rengøringsvejledning', hasSop: true}),
      previewField(3, 'ShowPdf', {label: 'Uden PDF', displayLabel: 'Uden PDF', hasSop: false}),
      previewField(4, 'None', {label: 'Husk handsker', displayLabel: 'Husk handsker', description: 'Altid ved foder'}),
    ]);
    detectChanges(fixture);

    const cards = Array.from(fixture.nativeElement.querySelectorAll('#compliancePreview > .card')) as HTMLElement[];
    expect(cards.map(c => c.dataset['fieldType'])).toEqual(['Signature', 'ShowPdf', 'ShowPdf', 'None']);

    const signature = card(1).querySelector('#compliancePreviewSignature-1')!;
    expect(signature.textContent!.trim()).toContain('Underskrift');
    expect(icons(1)).toEqual(['draw']);
    expect(card(1).querySelector('.compliance-preview-label')!.textContent!.trim()).toBe('Kontrolleret af *');

    const button = card(2).querySelector<HTMLButtonElement>('#compliancePreviewSop-2')!;
    expect(button.textContent!.trim()).toContain('SOP (PDF)');
    expect(button.disabled).toBe(true);
    expect(icons(2)).toEqual(['picture_as_pdf']);
    expect(card(2).textContent).toContain('Rengøringsvejledning');
    expect(card(2).textContent).not.toContain('Ingen PDF vedhæftet');
    expect(card(3).textContent).toContain('Ingen PDF vedhæftet');

    expect(icons(4)).toEqual(['info']);
    expect(card(4).querySelector('.compliance-preview-label')!.textContent!.trim()).toBe('Husk handsker');
    expect(card(4).textContent).toContain('Altid ved foder');
    expect(card(4).querySelector('input, textarea, button')).toBeNull();
  });
});
