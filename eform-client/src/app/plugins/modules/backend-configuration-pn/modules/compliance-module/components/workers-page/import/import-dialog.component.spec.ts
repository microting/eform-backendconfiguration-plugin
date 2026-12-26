import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of, throwError} from 'rxjs';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {
  WorkerImportPreviewModel, WorkerImportResultModel, WorkerImportRowModel, importCounts, importUnknownGroups,
} from '../../../models/compliance-workers.models';
import {ComplianceWorkerGroupsService} from '../../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {ComplianceWorkerImportDialogComponent} from './import-dialog.component';

const row = (rowNumber: number, status: WorkerImportRowModel['status'], extra: Partial<WorkerImportRowModel> = {})
  : WorkerImportRowModel => ({
  rowNumber, status, firstName: 'Mette', lastName: `Lund ${rowNumber}`, phone: '+4520112233', email: '',
  employeeNo: '', hireDate: '2026-03-01', roleName: 'Medarbejder', groups: [], properties: ['Bakkevej 14'],
  languageCode: 'da', referencePeriodMonths: 4, issues: [], ...extra,
});

const PREVIEW: WorkerImportPreviewModel = {
  fileName: 'medarbejdere.csv',
  rows: [
    row(2, 'ok', {groups: ['Foder']}),
    row(3, 'ok', {groups: ['Gylle'], issues: [
      {code: 'GroupNotFound', kind: 'warning', message: 'Medarbejdergruppen "Gylle" findes ikke', value: 'Gylle'},
    ]}),
    row(4, 'error', {issues: [{code: 'PhoneInvalid', kind: 'error', message: 'Dansk mobilnummer skal have 8 cifre'}]}),
    row(5, 'exists', {issues: [{code: 'Exists', kind: 'warning', message: 'Mobilnummeret findes.'}]}),
  ],
};
const RESULT: WorkerImportResultModel = {
  importedCount: 1,
  results: [
    {rowNumber: 2, name: 'Mette Lund 2', outcome: 'imported', siteId: 42},
    {rowNumber: 3, name: 'Mette Lund 3', outcome: 'failed', message: 'Telefonnummeret er i brug'},
    {rowNumber: 4, name: 'Mette Lund 4', outcome: 'skipped'},
  ],
};
const FILE = new File(['Fornavn;Efternavn'], 'medarbejdere.csv', {type: 'text/csv'});

/** N6: "Importér medarbejdere", the three steps. */
describe('ComplianceWorkerImportDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceWorkerImportDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let groups: Record<string, ReturnType<typeof vi.fn>>;

  async function render(preview: WorkerImportPreviewModel = PREVIEW): Promise<void> {
    dialogRef = {close: vi.fn()};
    service = {
      importDryRun: vi.fn(() => of({success: true, message: '', model: structuredClone(preview)})),
      importCommit: vi.fn(() => of({success: true, message: '', model: structuredClone(RESULT)})),
      importTemplate: vi.fn(() => of(new Blob(['x']))),
    };
    groups = {create: vi.fn(() => of({success: true, message: '', model: {tagId: 9}}))};
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerImportDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: ComplianceWorkersService, useValue: service},
        {provide: ComplianceWorkerGroupsService, useValue: groups},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceWorkerImportDialogComponent);
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const all = (selector: string): HTMLElement[] => Array.from(fixture.nativeElement.querySelectorAll(selector));
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  async function click(selector: string): Promise<void> {
    q<HTMLElement>(selector)!.click();
    await settle();
  }

  async function chooseFile(): Promise<void> {
    fixture.componentInstance.choose(FILE);
    await settle();
  }

  it('step 1: the steps, the drop zone, the templates and the column guide; no SMS anywhere', async () => {
    await render();

    expect(all('.complianceWorkerImportStep').map(x => x.textContent!.trim()))
      .toEqual(['1 Vælg fil', '2 Tjek rækker', '3 Færdig']);
    expect(q('.complianceWorkerImportStep[data-step="file"]')!.getAttribute('aria-current')).toBe('step');
    expect(text('#complianceWorkerImportDrop')).toContain('Træk en CSV- eller XLSX-fil hertil');
    expect(q<HTMLInputElement>('#complianceWorkerImportFile')!.accept).toBe('.csv,.xlsx');
    expect(all('#complianceWorkerImportGuide tbody tr')).toHaveLength(12);
    expect(fixture.nativeElement.textContent.toLowerCase()).not.toContain('sms');

    await click('#complianceWorkerImportTemplate-csv');
    expect(service.importTemplate).toHaveBeenCalledWith('csv');
  });

  it('step 2: the counts, the rows with their issues and the commit button for the Klar rows', async () => {
    await render();
    await chooseFile();

    expect(service.importDryRun).toHaveBeenCalledWith(FILE);
    expect(q('#complianceWorkerImportDialog')!.getAttribute('data-step')).toBe('check');
    expect(text('#complianceWorkerImportCounts')).toContain('Fil: medarbejdere.csv · 4 rækker');
    expect(all('#complianceWorkerImportCounts .badge').map(x => x.textContent!.trim()))
      .toEqual(['2 klar', '1 med fejl', '1 findes allerede']);
    expect(all('.complianceWorkerImportRow').map(x => x.getAttribute('data-status')))
      .toEqual(['ok', 'ok', 'error', 'exists']);
    expect(text('.complianceWorkerImportRow[data-row="4"] .complianceWorkerImportIssue'))
      .toBe('Dansk mobilnummer skal have 8 cifre');
    expect(text('.complianceWorkerImportRow[data-row="2"] .complianceWorkerImportStatus')).toBe('Klar');
    expect(text('#complianceWorkerImportCommit')).toBe('Importér 2 medarbejdere');
    expect(q<HTMLButtonElement>('#complianceWorkerImportCommit')!.disabled).toBe(false);
    expect(fixture.nativeElement.textContent.toLowerCase()).not.toContain('sms');
  });

  it('step 2 with nothing Klar: the commit button is disabled', async () => {
    await render({fileName: 'a.csv', rows: [row(2, 'error'), row(3, 'exists')]});
    await chooseFile();

    expect(text('#complianceWorkerImportCommit')).toBe('Importér 0 medarbejdere');
    expect(q<HTMLButtonElement>('#complianceWorkerImportCommit')!.disabled).toBe(true);
  });

  it('"Opret ‹gruppe›" creates the group through Grupper and checks the same file again', async () => {
    await render();
    await chooseFile();

    expect(all('.complianceWorkerImportCreateGroup').map(x => x.getAttribute('data-group'))).toEqual(['Gylle']);
    await click('.complianceWorkerImportCreateGroup');

    expect(groups.create).toHaveBeenCalledWith({name: 'Gylle', description: null});
    expect(service.importDryRun).toHaveBeenCalledTimes(2);
    expect(service.importDryRun).toHaveBeenLastCalledWith(FILE);
  });

  it('a refused file stays on step 1 with the server\'s reason', async () => {
    await render();
    service.importDryRun.mockReturnValue(throwError(() => ({success: false, message: 'Filen kunne ikke læses.'})));
    await chooseFile();

    expect(q('#complianceWorkerImportDialog')!.getAttribute('data-step')).toBe('file');
    expect(text('#complianceWorkerImportError')).toBe('Filen kunne ikke læses.');
  });

  it('"Vælg en anden fil" goes back to step 1', async () => {
    await render();
    await chooseFile();
    await click('#complianceWorkerImportAnotherBtn');

    expect(q('#complianceWorkerImportDialog')!.getAttribute('data-step')).toBe('file');
  });

  it('step 3: the count, the failed rows, and "Luk" hands the imported workers to the page', async () => {
    await render();
    await chooseFile();
    await click('#complianceWorkerImportCommit');

    expect(service.importCommit).toHaveBeenCalledWith(FILE);
    expect(text('#complianceWorkerImportDone')).toBe('1 medarbejdere er importeret. De er markeret med grønt i listen.');
    expect(text('#complianceWorkerImportFailures')).toBe('Række 3 · Mette Lund 3: Telefonnummeret er i brug');
    expect(fixture.nativeElement.textContent.toLowerCase()).not.toContain('sms');

    await click('#complianceWorkerImportCloseBtn');
    expect(dialogRef.close).toHaveBeenCalledWith({importedSiteIds: [42]});
  });

  it('"Annullér" before any import closes with nothing', async () => {
    await render();
    await click('#complianceWorkerImportCancelBtn');

    expect(dialogRef.close).toHaveBeenCalledWith(undefined);
  });
});

describe('import helpers', () => {
  it('counts the statuses and lists each unknown group once, ignoring case', () => {
    const rows = [
      ...PREVIEW.rows,
      row(6, 'ok', {issues: [{code: 'GroupNotFound', kind: 'warning', message: '', value: 'gylle'},
        {code: 'GroupNotFound', kind: 'warning', message: '', value: 'Slagtesvin'}]}),
    ];

    expect(importCounts(rows)).toEqual({ok: 3, error: 1, exists: 1});
    expect(importUnknownGroups(rows)).toEqual(['Gylle', 'Slagtesvin']);
  });
});
