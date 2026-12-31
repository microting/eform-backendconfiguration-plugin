/**
 * The "Rapporter" tab (p4s5, p4s6): mirrors Infrastructure/Models/ComplianceReports/ControlReportRequestModels.cs and
 * SavedControlReportModels.cs, and the enums of Microting.EformBackendConfigurationBase.Infrastructure.Const
 * (ControlReportEnums.cs; sent as numbers). Dates arrive as text or as the Date the interceptor made (see serverDate).
 */

export enum ControlReportPeriodKind {
  YearToDate = 1,
  CalendarYear = 2,
  Free = 3,
}

export enum ControlReportDateFormat {
  /** "3. jan" */
  DayMonthName = 1,
  /** "fr 03.01" */
  WeekdayDate = 2,
  /** "03.01.2026" */
  Date = 3,
}

export enum ControlReportTableLayout {
  DatesInColumns = 1,
  DatesInRows = 2,
}

export enum ControlReportOrientation {
  Portrait = 1,
  Landscape = 2,
}

/** Flags. */
export enum ControlReportContent {
  None = 0,
  KeyFigures = 1,
  SubControls = 2,
  CommentsAndReminders = 4,
  Deviations = 8,
  ImageAppendix = 16,
}

/** Every content box ticked: the form's default. */
export const CONTROL_REPORT_ALL_CONTENT = ControlReportContent.KeyFigures | ControlReportContent.SubControls
  | ControlReportContent.CommentsAndReminders | ControlReportContent.Deviations | ControlReportContent.ImageAppendix;

/** What a render or a save chooses (ControlReportSpecModel). One report is made per property (CHR). */
export interface ControlReportSpecModel {
  setId: number;
  /** null: every live property of the set. */
  propertyIds: number[] | null;
  /** Only the controls in this control folder or below it; null: every folder. */
  controlFolderId: number | null;
  /** The set's templates the user unticked. */
  excludedTemplateIds: number[];
  periodKind: ControlReportPeriodKind;
  /** The year of a CalendarYear period. */
  periodYear: number | null;
  /** "yyyy-MM-dd": the first day of a Free period. */
  periodFrom: string | null;
  /** "yyyy-MM-dd": the last day of a Free period. */
  periodTo: string | null;
  dateFormat: ControlReportDateFormat;
  tableLayout: ControlReportTableLayout;
  orientation: ControlReportOrientation;
  content: ControlReportContent;
  /** L5: a logbook report ("Logbog · navn") instead of a set's; read only while logbooks are on. */
  logbookTemplateId?: number | null;
}

/** The choices of the form: the live sets, and for the chosen set its properties and folders (ControlReportFormModel). */
export interface ControlReportFormModel {
  /** Locked first, then by name. */
  sets: ControlReportSetOptionModel[];
  /** The set the lists below belong to; null when none was asked for. */
  setId: number | null;
  properties: ControlReportPropertyOptionModel[];
  /** The top-level control folders that hold (or lie above) a template of the set. */
  folders: ControlReportFolderOptionModel[];
  /** The set's templates in no live control folder. */
  templates: ControlReportTemplateOptionModel[];
  /** L5: the logbooks a report can be made of; only sent while logbooks are on. */
  logbooks?: ControlReportLogbookOptionModel[];
}

/** A logbook of the form: the properties it is placed on or has registrations on, by name. */
export interface ControlReportLogbookOptionModel {
  id: number;
  name: string;
  properties: ControlReportPropertyOptionModel[];
}

export interface ControlReportSetOptionModel {
  id: number;
  name: string;
  isLocked: boolean;
  /** The set's live rollout properties: one report each (the list's Ejendomme and Rapporter). */
  propertyCount?: number;
}

/** Shown as "navn – CHR nr"; the client joins the two. */
export interface ControlReportPropertyOptionModel {
  id: number;
  name: string;
  chr: string | null;
}

export interface ControlReportFolderOptionModel {
  id: number;
  name: string;
  children: ControlReportFolderOptionModel[];
  /** The set's templates directly in this folder. */
  templates: ControlReportTemplateOptionModel[];
}

export interface ControlReportTemplateOptionModel {
  id: number;
  name: string;
}

/** The body of POST reports/saved (SaveControlReportModel): the spec, flat, plus the archive choices. */
export interface SaveControlReportModel extends ControlReportSpecModel {
  /** 1 to 250 characters after trimming. */
  name: string;
  archiveFolderId: number;
  /** Only for YearToDate and the current calendar year. */
  autoUpdate: boolean;
}

/** The body of PUT reports/saved/{id}/auto-update. */
export interface SavedControlReportAutoUpdateModel {
  on: boolean;
}

/** A saved report as "Gemt i Arkivet" lists it (SavedControlReportModel). */
export interface SavedControlReportModel {
  id: number;
  name: string;
  setName: string;
  archiveFolderId: number;
  archiveFolderName: string;
  /** "År til dato", "Kalenderår 2026" or "01.02.2026 – 31.03.2026". */
  periodText: string;
  autoUpdate: boolean;
  /**
   * Turning auto-update on would be accepted (not stopped, and År til dato or the current calendar year): the server's
   * own 409 rule. "Opdater hver måned" is offered only then.
   */
  mayAutoUpdate: boolean;
  /** The 1st of the month of the next update; null when it does not update itself. */
  nextRunOn: string | Date | null;
  /** Auto-update is off and an open file was deleted, or the folder is gone. */
  stopped: boolean;
  /** "Opdateres ikke længere: filen er slettet" when stopped. */
  stoppedText: string | null;
  /** The report's in-scope properties now: one file each is expected (the server's scope, as the monthly run's). */
  expectedFiles?: number;
  /** How many of those properties have a file; fewer shows "n af m ejendomme" (a save cut short). */
  archivedFiles?: number;
  /** One per property and year, by property name and year. */
  files: SavedControlReportFileModel[];
}

export interface SavedControlReportFileModel {
  propertyName: string;
  chr: string | null;
  year: number;
  fileId: number;
  updateCount: number;
  /** The last day the file covers. */
  lastCutOff: string | Date;
  /** The year is finished, or the property left the set. */
  closed: boolean;
  /** The archive file (or its content) was deleted. */
  deleted: boolean;
}

/** A rendered report: the PDF (one property) or the zip (several) and the server's file name. */
export interface ControlReportFile {
  blob: Blob;
  fileName: string;
}

/** Where the archive page lives; "Åbn i Arkivet" adds `folderId` and `file` (FilesContainerComponent's deep link). */
export const ARCHIVE_FILES_URL = '/plugins/backend-configuration-pn/files';

/** The live preview of Rapporter (ControlReportPreviewModel): the data each PDF is built from, one document per CHR. */
export interface ControlReportPreviewModel {
  documents: ControlReportPreviewDocumentModel[];
}

export interface ControlReportPreviewDocumentModel {
  propertyId: number;
  setName: string;
  propertyName: string;
  chr: string | null;
  /** "yyyy-MM-dd" (a DateOnly: the host DateInterceptor would turn a date-time string into a Date) */
  from: string;
  to: string;
  keyFigures: {done: number; due: number; percent: number | null; notDone: number};
  notDone: {controlName: string; areaName: string | null; date: string}[];
  controls: ControlReportPreviewControlModel[];
  deviationCount: number;
}

export interface ControlReportPreviewControlModel {
  name: string;
  groupName: string;
  areaName: string | null;
  rounds: {date: string; done: boolean; doneDate: string | null; initials: string | null}[];
}
