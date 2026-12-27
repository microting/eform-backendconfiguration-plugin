import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  CONTROL_REPORT_ALL_CONTENT,
  ControlReportLogbookOptionModel,
  ControlReportOrientation,
  ControlReportPeriodKind,
} from '../../models/compliance-reports.models';
import {ComplianceReportsService} from '../../services/compliance-reports.service';
import {COMPLIANCE_NOW} from '../start-dialog/start-dialog.component';
import {ComplianceLogbookReportPanelComponent} from './logbook-report-panel.component';

vi.mock('file-saver', () => ({saveAs: vi.fn()}));

const LOGBOOKS: ControlReportLogbookOptionModel[] = [
  {id: 7, name: 'Skadedyr', properties: [{id: 21, name: 'Nordgården', chr: '12345'}, {id: 22, name: 'Sydgården', chr: null}]},
  {id: 8, name: 'Døde dyr', properties: []},
];

/** Roadmap L5: "Logbogsrapport" on Rapporter. */
describe('ComplianceLogbookReportPanelComponent', () => {
  let fixture: ComponentFixture<ComplianceLogbookReportPanelComponent>;
  let render: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    render = vi.fn(() => of({blob: new Blob(['%PDF']), fileName: 'Logbog Skadedyr – CHR 12345 – 2026.pdf'}));
    TestBed.configureTestingModule({
      imports: [ComplianceLogbookReportPanelComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceReportsService, useValue: {render}},
        {provide: COMPLIANCE_NOW, useValue: () => new Date(Date.UTC(2026, 11, 20, 10))},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  function create(logbooks: ControlReportLogbookOptionModel[]): void {
    fixture = TestBed.createComponent(ComplianceLogbookReportPanelComponent);
    fixture.componentRef.setInput('logbooks', logbooks);
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const options = (selector: string) =>
    Array.from(q<HTMLSelectElement>(selector)!.options).map(o => o.textContent!.replace(/\s+/g, ' ').trim());

  it('offers the logbooks and the chosen one\'s properties', () => {
    create(LOGBOOKS);

    expect(options('#complianceLogbookReportLogbook')).toEqual(['Skadedyr', 'Døde dyr']);
    expect(options('#complianceLogbookReportProperty')).toEqual(['Alle ejendomme', 'Nordgården – CHR 12345', 'Sydgården']);
    expect(q('#complianceLogbookReportArchiveBtn')).toBeNull();
  });

  it('Gem som PDF renders the logbook report with the chosen property and period', () => {
    create(LOGBOOKS);
    const component = fixture.componentInstance;
    component.propertyId = 21;
    component.setPreset('lastYear');
    component.orientation = ControlReportOrientation.Portrait;
    detectChanges(fixture);

    q<HTMLButtonElement>('#complianceLogbookReportPdfBtn')!.click();

    expect(render).toHaveBeenCalledWith(expect.objectContaining({
      logbookTemplateId: 7, propertyIds: [21], periodKind: ControlReportPeriodKind.CalendarYear, periodYear: 2025,
      orientation: ControlReportOrientation.Portrait, content: CONTROL_REPORT_ALL_CONTENT,
    }));
  });

  it('a logbook with no property cannot be rendered', () => {
    create(LOGBOOKS);
    fixture.componentInstance.selectLogbook(8);
    detectChanges(fixture);

    expect(q<HTMLButtonElement>('#complianceLogbookReportPdfBtn')!.disabled).toBe(true);
  });

  it('says so when no logbook is placed or used', () => {
    create([]);

    expect(q('#complianceLogbookReportNone')!.textContent!.trim()).toBe('Ingen logbog er placeret eller brugt endnu.');
  });
});
