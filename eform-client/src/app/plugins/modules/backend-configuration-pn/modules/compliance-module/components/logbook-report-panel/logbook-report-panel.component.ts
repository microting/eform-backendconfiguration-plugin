import {Component, Input, OnDestroy, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCard} from '@angular/material/card';
import {TranslatePipe} from '@ngx-translate/core';
import {saveAs} from 'file-saver';
import {Subscription, finalize} from 'rxjs';
import {copenhagenDateKey} from '../../../../helpers';
import {
  CONTROL_REPORT_ALL_CONTENT,
  ControlReportDateFormat,
  ControlReportLogbookOptionModel,
  ControlReportOrientation,
  ControlReportPeriodKind,
  ControlReportSpecModel,
  ControlReportTableLayout,
} from '../../models/compliance-reports.models';
import {requireAnswer} from '../../services/compliance-errors';
import {ComplianceReportsService, REPORT_RENDER_ERROR} from '../../services/compliance-reports.service';
import {complianceErrorMessage} from '../../services/compliance-templates.service';
import {COMPLIANCE_NOW} from '../start-dialog/start-dialog.component';
import {EARLIEST_FROM, StatusPeriodPreset, resolvePeriod} from '../status-page/status-page.component';

/**
 * "Logbogsrapport" on Rapporter: one report per CHR of a logbook ("Logbog · navn · udfyldes ved behov"), with its
 * key figures, one row per registration with its answers, the deviations and follow-ups and the photos. Logbog,
 * Ejendomme (all, or one "navn – CHR"), Periode and Side; "Gem som PDF" downloads the PDF (the zip for several
 * properties). Not saved to the Arkiv in v1. Created by reports-page only while logbooks are on, with the form's
 * logbooks, so nothing here is fetched for a tenant without them.
 */
@Component({
  selector: 'app-compliance-logbook-report-panel',
  imports: [FormsModule, MatCard, TranslatePipe],
  templateUrl: './logbook-report-panel.component.html',
})
export class ComplianceLogbookReportPanelComponent implements OnDestroy {
  private service = inject(ComplianceReportsService);
  private now = inject(COMPLIANCE_NOW);

  @Input({required: true}) logbooks: ControlReportLogbookOptionModel[] = [];

  readonly earliestFrom = EARLIEST_FROM;
  readonly orientations = [
    {orientation: ControlReportOrientation.Portrait, id: 'portrait', label: 'Compliance module: Portrait'},
    {orientation: ControlReportOrientation.Landscape, id: 'landscape', label: 'Compliance module: Landscape'},
  ];

  /** The logbook to start with (Rapporter's opened row); null: the first. */
  @Input() logbookId: number | null = null;
  /** null: every property of the logbook. */
  propertyId: number | null = null;
  preset: StatusPeriodPreset = 'ytd';
  from = '';
  to = '';
  orientation = ControlReportOrientation.Landscape;
  rendering = false;
  error: string | null = null;

  private renderSub?: Subscription;

  constructor() {
    this.setPreset('ytd');
  }

  ngOnDestroy(): void {
    this.renderSub?.unsubscribe();
  }

  get today(): string {
    return copenhagenDateKey(this.now());
  }

  get year(): number {
    return Number(this.today.slice(0, 4));
  }

  /** The chosen logbook, else the first. */
  get logbook(): ControlReportLogbookOptionModel | null {
    return this.logbooks.find(x => x.id === this.logbookId) ?? this.logbooks[0] ?? null;
  }

  get validPeriod(): boolean {
    if (this.preset !== 'custom') {
      return true;
    }
    return !!this.from && !!this.to && this.from >= EARLIEST_FROM && this.from <= this.today && this.from <= this.to;
  }

  get canRun(): boolean {
    return !!this.logbook && this.logbook.properties.length > 0 && this.validPeriod;
  }

  get spec(): ControlReportSpecModel {
    const custom = this.preset === 'custom';
    return {
      setId: 0,
      logbookTemplateId: this.logbook!.id,
      propertyIds: this.propertyId == null ? null : [this.propertyId],
      controlFolderId: null,
      excludedTemplateIds: [],
      periodKind: this.periodKind,
      periodYear: this.periodYear,
      periodFrom: custom ? this.from : null,
      periodTo: custom ? this.to : null,
      dateFormat: ControlReportDateFormat.Date,
      tableLayout: ControlReportTableLayout.DatesInRows,
      orientation: this.orientation,
      content: CONTROL_REPORT_ALL_CONTENT,
    };
  }

  /** As on the set report (reports-page). */
  private get periodYear(): number | null {
    switch (this.preset) {
      case 'thisYear':
        return this.year;
      case 'lastYear':
        return this.year - 1;
      default:
        return null;
    }
  }

  private get periodKind(): ControlReportPeriodKind {
    switch (this.preset) {
      case 'ytd':
        return ControlReportPeriodKind.YearToDate;
      case 'custom':
        return ControlReportPeriodKind.Free;
      default:
        return ControlReportPeriodKind.CalendarYear;
    }
  }

  selectLogbook(id: number): void {
    this.logbookId = id;
    this.propertyId = null;
  }

  /** "Valgfri periode" starts from the period shown so far. The presets count from Copenhagen's today. */
  setPreset(preset: StatusPeriodPreset): void {
    this.preset = preset;
    const [year, month, day] = this.today.split('-').map(Number);
    const period = resolvePeriod(preset, new Date(year, month - 1, day));
    if (period) {
      this.from = period.from;
      this.to = period.to;
    }
  }

  savePdf(): void {
    if (this.rendering || !this.canRun) {
      return;
    }
    this.rendering = true;
    this.error = null;
    this.renderSub = this.service.render(this.spec)
      .pipe(requireAnswer(), finalize(() => (this.rendering = false)))
      .subscribe({
        next: file => saveAs(file.blob, file.fileName),
        error: e => (this.error = complianceErrorMessage(e) ?? REPORT_RENDER_ERROR),
      });
  }
}
