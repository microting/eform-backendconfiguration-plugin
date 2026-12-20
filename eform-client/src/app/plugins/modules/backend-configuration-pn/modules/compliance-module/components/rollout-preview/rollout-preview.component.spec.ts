import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlChange, ControlPreviewRowModel} from '../../models/compliance-rollouts.models';
import {ComplianceRolloutPreviewComponent} from './rollout-preview.component';

function row(overrides: Partial<ControlPreviewRowModel>): ControlPreviewRowModel {
  return {
    propertyId: 1, propertyName: 'Hovedgården', controlTemplateId: 10, name: 'Vandsystem', propertyLocationId: null,
    change: ControlChange.Unchanged, skippedReason: null, details: [], overwritesLocalEdit: false, ...overrides,
  };
}

describe('ComplianceRolloutPreviewComponent', () => {
  let fixture: ComponentFixture<ComplianceRolloutPreviewComponent>;

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [ComplianceRolloutPreviewComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const rowsOf = (group: string): string[] =>
    (Array.from(fixture.nativeElement.querySelectorAll(`#compliancePreview-${group} tbody tr`)) as HTMLElement[])
      .map(tr => (Array.from(tr.querySelectorAll('td')) as HTMLElement[])
        .map(td => td.textContent!.trim()).filter(Boolean).join(' ').replace(/\s+/g, ' '));

  it('groups rows as Ny, Ændret, Uændret, Udeladt and Springes over with their reasons, and flags local edits', () => {
    fixture = TestBed.createComponent(ComplianceRolloutPreviewComponent);
    fixture.componentRef.setInput('rows', [
      row({name: 'Gyllebeholder – Tank 1', change: ControlChange.New, details: ['Hver 3. måned']}),
      row({name: 'Vandsystem', change: ControlChange.Changed, details: ['Rytme: Hver måned → Hver uge'],
        overwritesLocalEdit: true}),
      row({name: 'Fodersystem', propertyName: 'Nørremark', change: ControlChange.Changed,
        details: ['Med i udrulningen igen', 'Navn: Foder → Fodersystem']}),
      row({name: 'Ventilation', change: ControlChange.Unchanged}),
      row({name: 'Halm', change: ControlChange.LeftOut, details: ['Opgaven slettes']}),
      row({name: 'Brandslukker', change: null, skippedReason: 'findes allerede via Egne 2026'}),
      row({name: 'Tom skabelon', change: null, skippedReason: 'Ingen felter vises'}),
    ]);
    detectChanges(fixture);

    const headings = (Array.from(fixture.nativeElement.querySelectorAll('section > span b')) as HTMLElement[])
      .map(b => b.textContent!.trim());
    expect(headings).toEqual(['Ny', 'Ændret', 'Uændret', 'Udeladt', 'Springes over']);
    expect(['new', 'changed', 'unchanged', 'leftOut', 'skipped']
      .map(g => q(`#compliancePreviewCount-${g}`)!.textContent!.trim())).toEqual(['1', '2', '1', '1', '2']);

    expect(rowsOf('new')).toEqual(['Hovedgården Gyllebeholder – Tank 1 Hver 3. måned']);
    expect(rowsOf('changed')).toEqual([
      'Hovedgården Vandsystem Rytme: Hver måned → Hver uge Overskriver en lokal ændring',
      'Nørremark Fodersystem Med i udrulningen igen · Navn: Foder → Fodersystem',
    ]);
    expect(rowsOf('unchanged')).toEqual(['Hovedgården Ventilation']);
    expect(rowsOf('leftOut')).toEqual(['Hovedgården Halm Opgaven slettes']);
    expect(rowsOf('skipped')).toEqual([
      'Hovedgården Brandslukker findes allerede via Egne 2026',
      'Hovedgården Tom skabelon Ingen felter vises',
    ]);
    expect(fixture.nativeElement.querySelectorAll('.compliance-preview-local-edit').length).toBe(1);
  });
});
