import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {CompliancePlanningService} from '../../services/compliance-planning.service';
import {ComplianceFeatureFlagsStore} from '../../services/compliance-feature-flags.store';
import {ComplianceLogbooksService} from '../../services/compliance-logbooks.service';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {ComplianceProgramPageComponent} from './program-page.component';

/** Roadmap L3: Program's "Logbøger" block exists only while logbooks are on (the flag off is also program-page.component.spec.ts). */
describe('ComplianceProgramPageComponent with logbooks', () => {
  let fixture: ComponentFixture<ComplianceProgramPageComponent>;
  let getLogbooks: ReturnType<typeof vi.fn>;

  function render(logbooks: boolean): void {
    getLogbooks = vi.fn(() => of({success: true, message: '', model: [
      {templateId: 7, name: 'Skadedyr', propertyCount: 1, entryCount: 0},
    ]}));
    TestBed.configureTestingModule({
      imports: [ComplianceProgramPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceControlSetsService, useValue: {getSets: vi.fn(() => of({success: true, message: '', model: []}))}},
        {provide: ComplianceTemplatesService, useValue: {getTemplates: vi.fn(() => of({success: true, message: '', model: []}))}},
        {provide: ComplianceLogbooksService, useValue: {getLogbooks}},
        {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: Router, useValue: {navigate: vi.fn()}},
        // E5: the Miljøtilsyn version banner reads its own route; hidden here.
        {provide: ApiBaseService, useValue: {get: vi.fn(() => of({success: true, model: {show: false, version: 1, newTemplateNames: []}}))}},
        {provide: CompliancePlanningService, useValue: {resetSetup: vi.fn()}},
      ],
    });
    TestBed.inject(ComplianceFeatureFlagsStore).logbooks.set(logbooks);
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceProgramPageComponent);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const q = (selector: string): HTMLElement | null => fixture.nativeElement.querySelector(selector);

  it('flag off: no Logbøger block and nothing read', () => {
    render(false);

    expect(q('#complianceLogbookRail')).toBeNull();
    expect(getLogbooks).not.toHaveBeenCalled();
  });

  it('flag on: the Logbøger block sits under the Kontroller list', () => {
    render(true);

    const rail = q('#complianceProgramLogbooks #complianceLogbookRail');
    expect(rail).not.toBeNull();
    expect(getLogbooks).toHaveBeenCalledTimes(1);
    expect(q('#complianceLogbook-7')!.textContent!.replace(/\s+/g, ' ').trim()).toBe('Skadedyr på 1 ejendom');
  });
});
