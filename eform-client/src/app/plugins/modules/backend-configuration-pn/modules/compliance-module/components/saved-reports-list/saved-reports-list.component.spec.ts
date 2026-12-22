import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {SavedControlReportModel} from '../../models/compliance-reports.models';
import {ComplianceReportsService} from '../../services/compliance-reports.service';
import {ComplianceSavedReportsListComponent} from './saved-reports-list.component';

function reports(): SavedControlReportModel[] {
  return [
    {
      id: 9, name: 'Miljø 2026', setName: 'Miljøtilsyn', archiveFolderId: 7, archiveFolderName: 'Rapporter',
      periodText: 'År til dato', autoUpdate: true, mayAutoUpdate: true, nextRunOn: '2027-01-01T00:00:00', stopped: false, stoppedText: null,
      files: [
        {propertyName: 'Ejendom A', chr: '12345', year: 2025, fileId: 41, updateCount: 12,
          lastCutOff: '2025-12-31T00:00:00', closed: true, deleted: false},
        {propertyName: 'Ejendom A', chr: '12345', year: 2026, fileId: 42, updateCount: 11,
          lastCutOff: '2026-11-30T00:00:00', closed: false, deleted: false},
      ],
    },
    {
      id: 8, name: 'Gammel', setName: 'Egne kontroller', archiveFolderId: 5, archiveFolderName: 'Drift',
      periodText: 'Kalenderår 2026', autoUpdate: false, mayAutoUpdate: false, nextRunOn: null, stopped: true,
      stoppedText: 'Opdateres ikke længere: filen er slettet',
      files: [{propertyName: 'Ejendom B', chr: null, year: 2026, fileId: 43, updateCount: 0,
        lastCutOff: '2026-05-31T00:00:00', closed: false, deleted: true}],
    },
    {
      id: 7, name: 'Paused', setName: 'Egne kontroller', archiveFolderId: 5, archiveFolderName: 'Drift',
      periodText: 'År til dato', autoUpdate: false, mayAutoUpdate: true, nextRunOn: null, stopped: false, stoppedText: null, files: [],
    },
  ];
}

describe('ComplianceSavedReportsListComponent', () => {
  let fixture: ComponentFixture<ComplianceSavedReportsListComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let list: SavedControlReportModel[];

  beforeEach(() => {
    list = reports();
    service = {
      getSaved: vi.fn(() => of({success: true, message: '', model: structuredClone(list)})),
      setAutoUpdate: vi.fn(() => of({success: true, message: ''})),
      delete: vi.fn(() => of({success: true, message: ''})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceSavedReportsListComponent, TranslateModule.forRoot()],
      providers: [provideRouter([]), {provide: ComplianceReportsService, useValue: service}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const all = <T extends HTMLElement>(selector: string): T[] => Array.from(fixture.nativeElement.querySelectorAll(selector));
  const clean = (el: Element | null) => el?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const row = (id: number) => `[data-report-id="${id}"]`;

  it('shows next update, per year count and cut-off, toggles Stop opdatering / Opdater hver måned, shows the stopped text, and links Åbn i Arkivet with folderId and file', async () => {
    fixture = TestBed.createComponent(ComplianceSavedReportsListComponent);
    await settle();

    expect(service.getSaved).toHaveBeenCalledTimes(1);
    expect(clean(q('#complianceSavedReportsTitle'))).toBe('Gemt i Arkivet (3)');
    expect(all('.complianceSavedReportName').map(clean)).toEqual(['Miljø 2026', 'Gammel', 'Paused']);
    expect(clean(q(`${row(9)} .complianceSavedReportNextRun`))).toBe('Næste opdatering 01.01.2027');
    expect(all(`${row(9)} .complianceSavedReportFile`).map(f => clean(f.querySelector('.complianceSavedReportFileText'))))
      .toEqual([
        'Ejendom A – CHR 12345 · 2025: opdateret 12 gange, til og med 31.12.2025 · Afsluttet',
        'Ejendom A – CHR 12345 · 2026: opdateret 11 gange, til og med 30.11.2026',
      ]);
    const links = all<HTMLAnchorElement>(`${row(9)} a.complianceSavedReportOpen`);
    expect(links.map(clean)).toEqual(['Åbn i Arkivet', 'Åbn i Arkivet']);
    expect(links.map(a => a.getAttribute('href'))).toEqual([
      '/plugins/backend-configuration-pn/files?folderId=7&file=41',
      '/plugins/backend-configuration-pn/files?folderId=7&file=42',
    ]);

    // Stopped: the server's text, no next update, no link to a deleted file, and no way to switch it on again.
    expect(clean(q(`${row(8)} .complianceSavedReportStopped`))).toBe('Opdateres ikke længere: filen er slettet');
    expect(q(`${row(8)} .complianceSavedReportNextRun`)).toBeNull();
    expect(q(`${row(8)} a.complianceSavedReportOpen`)).toBeNull();
    expect(clean(q(`${row(8)} .complianceSavedReportFileText`))).toBe('Ejendom B · 2026: opdateret 0 gange, til og med 31.05.2026');
    expect(q(`${row(8)} .complianceSavedReportToggle`)).toBeNull();

    // Stop opdatering, then the list is read again.
    expect(clean(q(`${row(9)} .complianceSavedReportToggle`))).toBe('Stop opdatering');
    list[0] = {...list[0], autoUpdate: false, nextRunOn: null};
    q<HTMLButtonElement>(`${row(9)} .complianceSavedReportToggle`)!.click();
    await settle();
    expect(service.setAutoUpdate).toHaveBeenCalledWith(9, false);
    expect(service.getSaved).toHaveBeenCalledTimes(2);
    expect(clean(q(`${row(9)} .complianceSavedReportToggle`))).toBe('Opdater hver måned');
    expect(q(`${row(9)} .complianceSavedReportNextRun`)).toBeNull();

    // Opdater hver måned; a refusal is shown as it comes and the list stays.
    service.setAutoUpdate.mockReturnValue(of({success: false, message: 'Rapporten kan ikke opdatere sig selv'}));
    q<HTMLButtonElement>(`${row(7)} .complianceSavedReportToggle`)!.click();
    await settle();
    expect(service.setAutoUpdate).toHaveBeenLastCalledWith(7, true);
    expect(clean(q('#complianceSavedReportsError'))).toBe('Rapporten kan ikke opdatere sig selv');
    expect(service.getSaved).toHaveBeenCalledTimes(2);

    // Slet removes the report from the list.
    q<HTMLButtonElement>(`${row(8)} .complianceSavedReportDelete`)!.click();
    await settle();
    expect(service.delete).toHaveBeenCalledWith(8);
    expect(all('.complianceSavedReportName').map(clean)).toEqual(['Miljø 2026', 'Paused']);
    expect(clean(q('#complianceSavedReportsTitle'))).toBe('Gemt i Arkivet (2)');
  });

  it('hides Opdater hver måned when the server would refuse it (a period that no longer grows)', async () => {
    list = [{
      id: 6, name: 'Kalenderår 2025', setName: 'Miljøtilsyn', archiveFolderId: 7, archiveFolderName: 'Rapporter',
      periodText: 'Kalenderår 2025', autoUpdate: false, mayAutoUpdate: false, nextRunOn: null, stopped: false,
      stoppedText: null, files: [],
    }];
    fixture = TestBed.createComponent(ComplianceSavedReportsListComponent);
    await settle();

    expect(clean(q('[data-report-id="6"] .complianceSavedReportName'))).toBe('Kalenderår 2025');
    expect(q('[data-report-id="6"] .complianceSavedReportToggle')).toBeNull();
    expect(q('[data-report-id="6"] .complianceSavedReportStopped')).toBeNull();
    expect(clean(q('[data-report-id="6"] .complianceSavedReportDelete'))).toBe('Slet');
    expect(service.setAutoUpdate).not.toHaveBeenCalled();
  });

  it('shows "n af m ejendomme" only when a report has fewer files than in-scope properties', async () => {
    const base = reports()[0];
    list = [
      {...base, id: 21, name: 'Afbrudt', expectedFiles: 3, archivedFiles: 1},
      {...base, id: 22, name: 'Hel', expectedFiles: 2, archivedFiles: 2},
      {...base, id: 23, name: 'Ingen filer', expectedFiles: 2, archivedFiles: 0, files: []},
    ];
    fixture = TestBed.createComponent(ComplianceSavedReportsListComponent);
    await settle();

    expect(clean(q(`${row(21)} .complianceSavedReportMissing`))).toBe('1 af 3 ejendomme');
    expect(q(`${row(22)} .complianceSavedReportMissing`)).toBeNull();
    expect(clean(q(`${row(23)} .complianceSavedReportMissing`))).toBe('0 af 2 ejendomme');
    // Without the counts (as in the other cases) nothing is shown.
    list = reports();
    fixture.destroy();
    fixture = TestBed.createComponent(ComplianceSavedReportsListComponent);
    await settle();
    expect(all('.complianceSavedReportMissing')).toEqual([]);
  });

  it('puts a report the page saved first, replacing one with the same id', async () => {
    fixture = TestBed.createComponent(ComplianceSavedReportsListComponent);
    await settle();

    fixture.componentInstance.add({...reports()[2], id: 10, name: 'Ny'});
    fixture.componentInstance.add({...reports()[1], name: 'Gammel, igen'});
    await settle();
    expect(all('.complianceSavedReportName').map(clean)).toEqual(['Gammel, igen', 'Ny', 'Miljø 2026', 'Paused']);
    expect(clean(q('#complianceSavedReportsTitle'))).toBe('Gemt i Arkivet (4)');
  });
});
