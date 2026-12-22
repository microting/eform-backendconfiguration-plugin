import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {By} from '@angular/platform-browser';
import {NoopAnimationsModule} from '@angular/platform-browser/animations';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Subject, of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ArchiveFolderModel} from '../../../../models';
import {BackendConfigurationPnArchiveFoldersService} from '../../../../services';
import {ArchiveFolderPickerComponent} from '../../../files/components/archive-folder-picker/archive-folder-picker.component';
import {
  CONTROL_REPORT_ALL_CONTENT,
  ControlReportDateFormat,
  ControlReportOrientation,
  ControlReportPeriodKind,
  ControlReportSpecModel,
  ControlReportTableLayout,
  SavedControlReportModel,
} from '../../models/compliance-reports.models';
import {ComplianceReportsService} from '../../services/compliance-reports.service';
import {ComplianceReportSaveDialogComponent, ReportSaveDialogData} from './report-save-dialog.component';

const SPEC: ControlReportSpecModel = {
  setId: 1, propertyIds: null, controlFolderId: null, excludedTemplateIds: [],
  periodKind: ControlReportPeriodKind.YearToDate, periodYear: null, periodFrom: null, periodTo: null,
  dateFormat: ControlReportDateFormat.DayMonthName, tableLayout: ControlReportTableLayout.DatesInColumns,
  orientation: ControlReportOrientation.Landscape, content: CONTROL_REPORT_ALL_CONTENT,
};

function folder(id: number, name: string, extra: Partial<ArchiveFolderModel> = {}): ArchiveFolderModel {
  return {id, name, parentId: null, isDefault: false, count: 0, readGroups: [], ownGroups: false, restricted: false, ...extra};
}

const SAVED: SavedControlReportModel = {
  id: 9, name: 'Kontrolrapport 2026', setName: 'Miljøtilsyn', archiveFolderId: 7, archiveFolderName: 'Rapporter',
  periodText: 'År til dato', autoUpdate: true, mayAutoUpdate: true, nextRunOn: '2027-01-01T00:00:00', stopped: false, stoppedText: null,
  files: [],
};

describe('ComplianceReportSaveDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceReportSaveDialogComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let folders: {getFolders: ReturnType<typeof vi.fn>};
  let dialogRef: {close: ReturnType<typeof vi.fn>};

  function setUp(data: ReportSaveDialogData): void {
    service = {save: vi.fn()};
    folders = {getFolders: vi.fn(() => of({success: true, message: '', model: [folder(7, 'Rapporter'), folder(8, 'Drift')]}))};
    dialogRef = {close: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceReportSaveDialogComponent, NoopAnimationsModule, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceReportsService, useValue: service},
        {provide: BackendConfigurationPnArchiveFoldersService, useValue: folders},
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: data},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceReportSaveDialogComponent);
    detectChanges(fixture);
  }

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T => fixture.nativeElement.querySelector(selector);
  const clean = (el: Element | null) => el?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const saveBtn = () => q<HTMLButtonElement>('#complianceReportSaveBtn');

  async function typeName(value: string): Promise<void> {
    const input = q<HTMLInputElement>('#complianceReportSaveName');
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await settle();
  }

  async function chooseFolder(id: number): Promise<void> {
    fixture.debugElement.query(By.directive(ArchiveFolderPickerComponent))
      .componentInstance.valueChange.emit(id);
    await settle();
  }

  it('requires a name and a folder, posts the save, and adds the report to Gemt i Arkivet', async () => {
    setUp({spec: SPEC, mayAutoUpdate: true});
    await settle();
    const answer = new Subject<{success: boolean; message: string; model: SavedControlReportModel}>();
    service.save.mockReturnValue(answer);

    expect(folders.getFolders).toHaveBeenCalledWith([]);
    expect(clean(q('label[for="complianceReportSaveName"]'))).toBe('Navn *');
    const picker = fixture.debugElement.query(By.directive(ArchiveFolderPickerComponent)).componentInstance as ArchiveFolderPickerComponent;
    expect(picker.label).toBe('Compliance module: Folder in the archive');
    // The archive's folder options, as the upload page lists them (tree order: by name).
    expect(picker.options.map(o => o.label)).toEqual(['Drift', 'Rapporter']);
    // On by default for a period that still grows.
    expect(q<HTMLInputElement>('#complianceReportSaveAutoUpdate').checked).toBe(true);
    expect(clean(q<HTMLInputElement>('#complianceReportSaveAutoUpdate').parentElement))
      .toBe('Opdater automatisk hver måned');

    expect(saveBtn().disabled).toBe(true);
    await typeName('   ');
    await chooseFolder(7);
    expect(saveBtn().disabled).toBe(true);
    await typeName(' Kontrolrapport 2026 ');
    expect(saveBtn().disabled).toBe(false);

    saveBtn().click();
    await settle();
    expect(service.save).toHaveBeenCalledWith({
      ...SPEC, name: 'Kontrolrapport 2026', archiveFolderId: 7, autoUpdate: true,
    });
    expect(saveBtn().disabled).toBe(true);
    expect(q<HTMLInputElement>('#complianceReportSaveName').disabled).toBe(true);

    answer.next({success: true, message: '', model: SAVED});
    answer.complete();
    await settle();
    // The page adds what the dialog closes with to "Gemt i Arkivet".
    expect(dialogRef.close).toHaveBeenCalledWith(SAVED);
  });

  it('hides Opdater automatisk hver måned for a fixed period, never sends it, and shows a refusal as it comes', async () => {
    setUp({spec: {...SPEC, periodKind: ControlReportPeriodKind.CalendarYear, periodYear: 2025}, mayAutoUpdate: false});
    await settle();
    service.save.mockReturnValue(of({success: false, message: 'Mappen findes ikke'}));

    expect(q('#complianceReportSaveAutoUpdate')).toBeNull();
    await typeName('Kalenderår 2025');
    await chooseFolder(8);
    saveBtn().click();
    await settle();

    expect(service.save).toHaveBeenCalledWith(expect.objectContaining({
      periodKind: 2, periodYear: 2025, name: 'Kalenderår 2025', archiveFolderId: 8, autoUpdate: false,
    }));
    expect(clean(q('#complianceReportSaveError'))).toBe('Mappen findes ikke');
    expect(dialogRef.close).not.toHaveBeenCalled();
    expect(saveBtn().disabled).toBe(false);

    q<HTMLButtonElement>('#complianceReportSaveCancelBtn').click();
    expect(dialogRef.close).toHaveBeenCalledWith();
  });
});
