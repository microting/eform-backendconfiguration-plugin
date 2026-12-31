import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideRouter} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlReportFormModel} from '../../models/compliance-reports.models';
import {ComplianceFeatureFlagsStore} from '../../services/compliance-feature-flags.store';
import {ComplianceReportsService} from '../../services/compliance-reports.service';
import {ComplianceReportsPageComponent} from './reports-page.component';

/** Roadmap L5: "Logbogsrapport" exists only while logbooks are on (the flag off is also reports-page.component.spec.ts). */
describe('ComplianceReportsPageComponent with logbooks', () => {
  let fixture: ComponentFixture<ComplianceReportsPageComponent>;

  function render(flag: boolean, form: Partial<ControlReportFormModel>): void {
    const model: ControlReportFormModel = {sets: [], setId: null, properties: [], folders: [], templates: [], ...form};
    TestBed.configureTestingModule({
      imports: [ComplianceReportsPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]),
        {provide: ComplianceReportsService, useValue: {
          getForm: vi.fn(() => of({success: true, message: '', model})),
          getSaved: vi.fn(() => of({success: true, message: '', model: []})),
          render: vi.fn(),
          preview: vi.fn(() => of({success: true, message: '', model: {documents: []}})),
        }},
        {provide: MatDialog, useValue: {open: vi.fn()}},
      ],
    });
    TestBed.inject(ComplianceFeatureFlagsStore).logbooks.set(flag);
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceReportsPageComponent);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const q = (selector: string): HTMLElement | null => fixture.nativeElement.querySelector(selector);
  const LOGBOOKS = [{id: 7, name: 'Skadedyr', properties: [{id: 21, name: 'Nordgården', chr: null}]}];

  it('flag off: no Logbogsrapport, even if the form had logbooks', () => {
    render(false, {logbooks: LOGBOOKS});

    expect(q('#complianceLogbookReport')).toBeNull();
  });

  it('flag on: the logbook\'s row opens Logbogsrapport, with the form\'s logbooks', () => {
    render(true, {logbooks: LOGBOOKS});
    q('#complianceReportsOpenLogbook-7')!.click();
    detectChanges(fixture);

    expect(q('#complianceLogbookReport')).not.toBeNull();
    expect(q('#complianceLogbookReportTitle')!.textContent!.trim()).toBe('Logbogsrapport');
  });

  it('flag on but no logbooks sent: nothing new', () => {
    render(true, {});

    expect(q('#complianceLogbookReport')).toBeNull();
  });
});
