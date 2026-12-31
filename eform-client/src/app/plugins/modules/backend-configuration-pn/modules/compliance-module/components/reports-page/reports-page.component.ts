import {Component, OnDestroy, OnInit, ViewChild, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCard} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {saveAs} from 'file-saver';
import {Subscription, finalize} from 'rxjs';
import {
  CONTROL_REPORT_ALL_CONTENT,
  ControlReportContent,
  ControlReportDateFormat,
  ControlReportFolderOptionModel,
  ControlReportFormModel,
  ControlReportOrientation,
  ControlReportPeriodKind,
  ControlReportSpecModel,
  ControlReportTableLayout,
  ControlReportTemplateOptionModel,
  SavedControlReportModel,
} from '../../models/compliance-reports.models';
import {copenhagenDateKey} from '../../../../helpers';
import {complianceErrorMessage} from '../../services/compliance-templates.service';
import {ComplianceFeatureFlagsStore} from '../../services/compliance-feature-flags.store';
import {requireAnswer} from '../../services/compliance-errors';
import {
  ComplianceReportsService,
  REPORT_RENDER_ERROR,
  REPORTS_LOAD_ERROR,
} from '../../services/compliance-reports.service';
import {ComplianceLogbookReportPanelComponent} from '../logbook-report-panel/logbook-report-panel.component';
import {ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';
import {ComplianceReportSaveDialogComponent, ReportSaveDialogData} from '../report-save-dialog/report-save-dialog.component';
import {ComplianceSavedReportsListComponent} from '../saved-reports-list/saved-reports-list.component';
import {COMPLIANCE_NOW} from '../start-dialog/start-dialog.component';
import {EARLIEST_FROM, StatusPeriodPreset, resolvePeriod} from '../status-page/status-page.component';

/** A control the report can hold, and the folder it lies in (null: in no folder). */
export interface ReportTemplateRow extends ControlReportTemplateOptionModel {
  folderName: string | null;
}

/** The "Indhold" boxes, in the order the form shows them. */
export const REPORT_CONTENT_OPTIONS: {flag: ControlReportContent; label: string}[] = [
  {flag: ControlReportContent.KeyFigures, label: 'Compliance module: Key figures'},
  {flag: ControlReportContent.SubControls, label: 'Compliance module: Report sub-controls'},
  {flag: ControlReportContent.CommentsAndReminders, label: 'Compliance module: Comments and reminders'},
  {flag: ControlReportContent.Deviations, label: 'Compliance module: Deviations'},
  {flag: ControlReportContent.ImageAppendix, label: 'Compliance module: Image appendix'},
];

/** "Tabel". The ids are the elements' (complianceReportsTable-<id>). */
export const REPORT_TABLE_LAYOUT_OPTIONS: {layout: ControlReportTableLayout; id: string; label: string}[] = [
  {layout: ControlReportTableLayout.DatesInColumns, id: 'columns', label: 'Compliance module: Dates in columns'},
  {layout: ControlReportTableLayout.DatesInRows, id: 'rows', label: 'Compliance module: Dates in rows'},
];

/** "Side". The ids are the elements' (complianceReportsOrientation-<id>). */
export const REPORT_ORIENTATION_OPTIONS: {orientation: ControlReportOrientation; id: string; label: string}[] = [
  {orientation: ControlReportOrientation.Portrait, id: 'portrait', label: 'Compliance module: Portrait'},
  {orientation: ControlReportOrientation.Landscape, id: 'landscape', label: 'Compliance module: Landscape'},
];

/** "Datoformat", as each format writes 3 January 2026. */
export const REPORT_DATE_FORMAT_OPTIONS: {format: ControlReportDateFormat; label: string}[] = [
  {format: ControlReportDateFormat.DayMonthName, label: 'Compliance module: Date format day and month name'},
  {format: ControlReportDateFormat.WeekdayDate, label: 'Compliance module: Date format weekday and date'},
  {format: ControlReportDateFormat.Date, label: 'Compliance module: Date format date'},
];

/** Every template in a folder and its subfolders, in tree order. */
function folderTemplates(folder: ControlReportFolderOptionModel): ReportTemplateRow[] {
  return [
    ...folder.templates.map(t => ({...t, folderName: folder.name})),
    ...folder.children.flatMap(child => folderTemplates(child)),
  ];
}

/** What Rapporter shows: the list of controls and logbooks, a set's builder or a logbook's report. */
type ReportsView = 'list' | 'builder' | 'logbook';

/**
 * "Rapporter" opens on a list (Skallen's): one row per control set (locked first) and, while logbooks are on, per
 * logbook, with Ejendomme, Rapporter ("n (én pr. CHR)": one report per property) and Periode (År til dato with its
 * days). A set's row opens the builder below for that set, a logbook's row "Logbogsrapport" for that logbook; "Alle
 * kontroller" goes back. "Gemt i Arkivet" stays below in every view.
 *
 * The builder: a control report per CHR. Kontrolsæt, Ejendomme (all, or one "navn – CHR"), Kontrolområde (all, or one
 * top folder) with its controls to untick, Periode, Tabel, Datoformat, Side and Indhold. "Gem som PDF" downloads the
 * PDF (the zip for several properties) under the server's name; "Gem i Arkivet" opens the save dialog, and a saved
 * report is put first in "Gemt i Arkivet". The defaults are those of ControlReportSpecModel. A server refusal is shown
 * as it comes. While logbooks are on and the form sends its logbooks, a logbook's row opens "Logbogsrapport"
 * (ComplianceLogbookReportPanelComponent); off, it is never created.
 */
@Component({
  selector: 'app-compliance-reports-page',
  imports: [
    FormsModule, MatCard, MatIcon, TranslatePipe, ComplianceLogbookReportPanelComponent, ComplianceModuleTabsComponent,
    CompliancePageTitleComponent,
    ComplianceSavedReportsListComponent,
  ],
  templateUrl: './reports-page.component.html',
})
export class ComplianceReportsPageComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceReportsService);
  private dialog = inject(MatDialog);
  private now = inject(COMPLIANCE_NOW);
  private translate = inject(TranslateService);
  readonly flags = inject(ComplianceFeatureFlagsStore);

  @ViewChild(ComplianceSavedReportsListComponent) savedList?: ComplianceSavedReportsListComponent;

  readonly contentOptions = REPORT_CONTENT_OPTIONS;
  readonly dateFormatOptions = REPORT_DATE_FORMAT_OPTIONS;
  readonly tableLayoutOptions = REPORT_TABLE_LAYOUT_OPTIONS;
  readonly orientationOptions = REPORT_ORIENTATION_OPTIONS;
  readonly earliestFrom = EARLIEST_FROM;

  view: ReportsView = 'list';
  /** The logbook whose row was opened. */
  logbookId: number | null = null;

  form: ControlReportFormModel | null = null;
  setId: number | null = null;
  /** null: "Alle ejendomme". */
  propertyId: number | null = null;
  /** null: "Alle kontrolområder". */
  folderId: number | null = null;
  /** The controls the user unticked. */
  excluded = new Set<number>();

  preset: StatusPeriodPreset = 'ytd';
  from = '';
  to = '';

  tableLayout = ControlReportTableLayout.DatesInColumns;
  dateFormat = ControlReportDateFormat.DayMonthName;
  orientation = ControlReportOrientation.Landscape;
  content: number = CONTROL_REPORT_ALL_CONTENT;

  rendering = false;
  error: string | null = null;

  private formSub?: Subscription;
  private renderSub?: Subscription;

  ngOnInit(): void {
    this.setPreset('ytd');
    this.loadForm(null);
  }

  ngOnDestroy(): void {
    this.formSub?.unsubscribe();
    this.renderSub?.unsubscribe();
  }

  /**
   * Today as "yyyy-MM-dd" on the Copenhagen calendar, as the server reads it (ComplianceFutureTaskGuard
   * .TodayInCopenhagen), read at each use: a page left open over New Year moves on with the server.
   */
  get today(): string {
    return copenhagenDateKey(this.now());
  }

  /** The year "Kalenderår" counts from: this one and the one before, as on Status. */
  get year(): number {
    return Number(this.today.slice(0, 4));
  }

  /** The list's Periode: År til dato's first and last day, "1. jan. 2026 – 28. dec. 2026" in the current language. */
  get listPeriod(): string {
    const period = resolvePeriod('ytd', this.todayDate)!;
    const locales = [this.translate.getCurrentLang(), 'da'].filter((x): x is string => !!x);
    const format = new Intl.DateTimeFormat(locales, {day: 'numeric', month: 'short', year: 'numeric'});
    const day = (iso: string) => {
      const [y, m, d] = iso.split('-').map(Number);
      return format.format(new Date(y, m - 1, d));
    };
    return `${day(period.from)} – ${day(period.to)}`;
  }

  /** The list shows nothing: no set, and no logbook row either. */
  get listEmpty(): boolean {
    return !!this.form && !this.form.sets.length && !(this.flags.logbooks() && this.form.logbooks?.length);
  }

  /** Copenhagen's today as a local Date (what resolvePeriod counts from). */
  private get todayDate(): Date {
    const [year, month, day] = this.today.split('-').map(Number);
    return new Date(year, month - 1, day);
  }

  /**
   * A set's row: its builder, fresh. The first set's form is read on load, so opening that set reads nothing more
   * unless its read failed or has not answered yet.
   */
  openSet(setId: number): void {
    this.view = 'builder';
    if (setId !== this.setId || !this.setForm) {
      this.selectSet(setId);
      return;
    }
    this.propertyId = null;
    this.folderId = null;
    this.excluded = new Set();
  }

  /** A logbook's row: "Logbogsrapport" for it. */
  openLogbook(logbookId: number): void {
    this.view = 'logbook';
    this.logbookId = logbookId;
  }

  /** The breadcrumb's last part: the open set's or logbook's name. */
  get openName(): string | null {
    if (this.view === 'logbook') {
      return this.form?.logbooks?.find(logbook => logbook.id === this.logbookId)?.name ?? null;
    }
    return this.form?.sets.find(set => set.id === this.setId)?.name ?? null;
  }

  /** "Alle kontroller". */
  backToList(): void {
    this.view = 'list';
    this.logbookId = null;
  }

  /** The set's folders and properties apply to the set they came with only. */
  private get setForm(): ControlReportFormModel | null {
    return this.form && this.form.setId != null && this.form.setId === this.setId ? this.form : null;
  }

  get properties() {
    return this.setForm?.properties ?? [];
  }

  get folders(): ControlReportFolderOptionModel[] {
    return this.setForm?.folders ?? [];
  }

  /** "Kontroller i rapporten": the chosen folder's controls, or every control of the set. */
  get templates(): ReportTemplateRow[] {
    const form = this.setForm;
    if (!form) {
      return [];
    }
    if (this.folderId != null) {
      const folder = form.folders.find(f => f.id === this.folderId);
      return folder ? folderTemplates(folder) : [];
    }
    return [
      ...form.folders.flatMap(f => folderTemplates(f)),
      ...form.templates.map(t => ({...t, folderName: null})),
    ];
  }

  /** A period the server takes: Valgfri periode from 2000, Fra not after today and not after Til. */
  get validPeriod(): boolean {
    if (this.preset !== 'custom') {
      return true;
    }
    return !!this.from && !!this.to && this.from >= EARLIEST_FROM && this.from <= this.today && this.from <= this.to;
  }

  /** A set with properties, and a period the server takes. */
  get canRun(): boolean {
    return !!this.setForm && this.properties.length > 0 && this.validPeriod;
  }

  /** Auto-update is offered only for År til dato and the current calendar year (ControlReportPeriods.MayAutoUpdate). */
  get mayAutoUpdate(): boolean {
    return this.preset === 'ytd' || this.preset === 'thisYear';
  }

  get spec(): ControlReportSpecModel {
    const visible = new Set(this.templates.map(t => t.id));
    return {
      setId: this.setId!,
      propertyIds: this.propertyId == null ? null : [this.propertyId],
      controlFolderId: this.folderId,
      excludedTemplateIds: [...this.excluded].filter(id => visible.has(id)),
      periodKind: this.periodKind,
      periodYear: this.periodYear,
      periodFrom: this.preset === 'custom' ? this.from : null,
      periodTo: this.preset === 'custom' ? this.to : null,
      dateFormat: this.dateFormat,
      tableLayout: this.tableLayout,
      orientation: this.orientation,
      content: this.content,
    };
  }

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

  selectSet(setId: number): void {
    this.setId = setId;
    this.propertyId = null;
    this.folderId = null;
    this.excluded = new Set();
    this.loadForm(setId);
  }

  /** "Valgfri periode" starts from the period shown so far. The presets count from Copenhagen's today. */
  setPreset(preset: StatusPeriodPreset): void {
    this.preset = preset;
    const period = resolvePeriod(preset, this.todayDate);
    if (period) {
      this.from = period.from;
      this.to = period.to;
    }
  }

  toggleTemplate(id: number): void {
    if (!this.excluded.delete(id)) {
      this.excluded.add(id);
    }
  }

  hasContent(flag: ControlReportContent): boolean {
    return (this.content & flag) === flag;
  }

  toggleContent(flag: ControlReportContent): void {
    this.content ^= flag;
  }

  /** "Gem som PDF": one call at a time; the file is saved under the server's name. */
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
        // The service fails with {status, message}: the server's text, or null when it gave none.
        error: e => (this.error = complianceErrorMessage(e) ?? REPORT_RENDER_ERROR),
      });
  }

  /** "Gem i Arkivet": the dialog saves; what it closes with is put first in "Gemt i Arkivet". */
  saveToArchive(): void {
    if (!this.canRun) {
      return;
    }
    const data: ReportSaveDialogData = {spec: this.spec, mayAutoUpdate: this.mayAutoUpdate};
    this.dialog.open<ComplianceReportSaveDialogComponent, ReportSaveDialogData, SavedControlReportModel>(
      ComplianceReportSaveDialogComponent, {data, minWidth: 480, maxWidth: '95vw'})
      .afterClosed().subscribe(saved => {
        if (saved) {
          this.savedList?.add(saved);
        }
      });
  }

  /** The sets, then the chosen set's (the first set when none is chosen yet) properties and folders. */
  private loadForm(setId: number | null): void {
    this.formSub?.unsubscribe();
    this.formSub = this.service.getForm(setId).pipe(requireAnswer()).subscribe({
      next: result => {
        if (!result?.success) {
          this.error = complianceErrorMessage(result) ?? REPORTS_LOAD_ERROR;
          return;
        }
        this.error = null;
        this.form = result.model;
        if (setId == null && result.model.sets.length) {
          this.selectSet(result.model.sets[0].id);
        }
      },
      error: e => (this.error = complianceErrorMessage(e) ?? REPORTS_LOAD_ERROR),
    });
  }
}
