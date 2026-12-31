import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router, provideRouter} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Subject, of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {captureSaveAs} from '../../../../testing/capture-save-as';
import {useFixedUtcOffset} from '../../../calendar/services/fixed-offset-date.testing';
import {
  ControlReportFile,
  ControlReportFormModel,
  ControlReportPreviewDocumentModel,
  SavedControlReportModel,
} from '../../models/compliance-reports.models';
import {ComplianceReportsService} from '../../services/compliance-reports.service';
import {ComplianceReportSaveDialogComponent} from '../report-save-dialog/report-save-dialog.component';
import {ComplianceReportsPageComponent, REPORT_PREVIEW_DEBOUNCE_MS} from './reports-page.component';

const SETS = [
  {id: 1, name: 'Miljøtilsyn', isLocked: true},
  {id: 2, name: 'Egne kontroller', isLocked: false},
];

// Folder 3 holds template 10 and, in its subfolder 4, template 11; folder 5 holds 12; template 13 is in no folder.
const FORM: ControlReportFormModel = {
  sets: SETS,
  setId: 1,
  properties: [
    {id: 21, name: 'Ejendom A', chr: '12345'},
    {id: 22, name: 'Ejendom B', chr: null},
  ],
  folders: [
    {
      id: 3, name: 'Kontrolplan', templates: [{id: 10, name: 'Gyllebeholder'}],
      children: [{id: 4, name: 'Stald', children: [], templates: [{id: 11, name: 'Vandsystem'}]}],
    },
    {id: 5, name: 'Miljø', children: [], templates: [{id: 12, name: 'Foder'}]},
  ],
  templates: [{id: 13, name: 'Diverse'}],
};

// Dates as the server writes them: "yyyy-MM-dd" (the host DateInterceptor would turn a date-time string into a Date).
const PREVIEW: ControlReportPreviewDocumentModel = {
  propertyId: 21, setName: 'Miljøtilsyn', propertyName: 'Ejendom A', chr: '12345', from: '2026-01-01',
  to: '2026-12-20', keyFigures: {done: 1, due: 2, percent: 50, notDone: 1},
  notDone: [{controlName: 'Vandsystem', areaName: 'Stald', date: '2026-02-01'}],
  controls: [{name: 'Vandsystem', groupName: 'G', areaName: 'Stald', rounds: [
    {date: '2026-01-03', done: true, doneDate: '2026-01-04', initials: 'AB'},
    {date: '2026-02-01', done: false, doneDate: null, initials: null},
  ]}],
  deviationCount: 3,
};

const SAVED: SavedControlReportModel = {
  id: 9, name: 'Kontrolrapport 2026', setName: 'Miljøtilsyn', archiveFolderId: 7, archiveFolderName: 'Rapporter',
  periodText: 'År til dato', autoUpdate: true, mayAutoUpdate: true, nextRunOn: '2027-01-01T00:00:00', stopped: false, stoppedText: null,
  files: [],
};

describe('ComplianceReportsPageComponent', () => {
  let fixture: ComponentFixture<ComplianceReportsPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let dialog: {open: ReturnType<typeof vi.fn>};
  let dialogResult: SavedControlReportModel | undefined;

  beforeEach(() => {
    vi.useFakeTimers({toFake: ['Date']});
    vi.setSystemTime(new Date(2026, 11, 20, 10, 0, 0));
    dialogResult = undefined;
    service = {
      getForm: vi.fn((setId?: number) => of({
        success: true, message: '',
        model: setId == null ? {sets: SETS, setId: null, properties: [], folders: [], templates: []} : structuredClone(FORM),
      })),
      render: vi.fn(),
      preview: vi.fn(() => of({success: true, message: '', model: {documents: [PREVIEW]}})),
      getSaved: vi.fn(() => of({success: true, message: '', model: []})),
      save: vi.fn(),
      setAutoUpdate: vi.fn(),
      delete: vi.fn(),
    };
    dialog = {open: vi.fn(() => ({afterClosed: () => of(dialogResult)}))};
    TestBed.configureTestingModule({
      imports: [ComplianceReportsPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]),
        {provide: ComplianceReportsService, useValue: service},
        {provide: MatDialog, useValue: dialog},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  });

  afterEach(() => {
    fixture?.destroy();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  /** The page, opened on the first set's row (P5: Rapporter opens on the list; the builder is behind a row). */
  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceReportsPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
    fixture.nativeElement.querySelector('#complianceReportsOpenSet-1').click();
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  /** Past the preview's debounce (real timers: only Date is faked), then the read has landed. */
  async function rest(): Promise<void> {
    await new Promise(resolve => setTimeout(resolve, REPORT_PREVIEW_DEBOUNCE_MS + 50));
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T => fixture.nativeElement.querySelector(selector);
  const all = <T extends HTMLElement>(selector: string): T[] => Array.from(fixture.nativeElement.querySelectorAll(selector));
  const clean = (el: Element | null) => el?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const options = (selector: string) => all(`${selector} option`).map(clean);

  async function choose(selector: string, index: number): Promise<void> {
    const select = q<HTMLSelectElement>(selector);
    select.selectedIndex = index;
    select.dispatchEvent(new Event('change'));
    await settle();
  }

  async function click(selector: string): Promise<void> {
    q<HTMLElement>(selector).click();
    await settle();
  }

  it('loads the form for the chosen set, lists properties as "navn – CHR", unticks controls under a folder, and shows the CHR note', async () => {
    service.render.mockReturnValue(of({blob: new Blob(['%PDF']), fileName: 'r.pdf'}));
    const saveAs = captureSaveAs();
    try {
      await render();

      // The sets first, then the first set's properties and folders.
      expect(service.getForm.mock.calls).toEqual([[null], [1]]);
      expect(clean(q('#complianceReportsTitle'))).toBe('Egenkontrol');
      expect(options('#complianceReportsSet')).toEqual(['Miljøtilsyn', 'Egne kontroller']);
      expect(options('#complianceReportsProperty')).toEqual(['Alle ejendomme', 'Ejendom A – CHR 12345', 'Ejendom B']);
      expect(options('#complianceReportsFolder')).toEqual(['Alle kontrolområder', 'Kontrolplan', 'Miljø']);
      // All folders: every control of the set, ticked.
      const ticked = () => all<HTMLInputElement>('.complianceReportsTemplate input[type="checkbox"]')
        .map(i => [Number(i.dataset['templateId']), i.checked]);
      expect(ticked()).toEqual([[10, true], [11, true], [12, true], [13, true]]);
      expect(clean(q('#complianceReportsNote'))).toBe('Der laves én rapport pr. CHR. Rapporterne bruger kun initialer.');

      // The defaults: År til dato, dates in columns, "3. jan", landscape, every content box ticked.
      expect(q<HTMLSelectElement>('#complianceReportsPeriod').value).toBe('ytd');
      expect(q<HTMLInputElement>('#complianceReportsTable-columns').checked).toBe(true);
      expect(q<HTMLInputElement>('#complianceReportsDateFormat-1').checked).toBe(true);
      expect(clean(q('label[for="complianceReportsDateFormat-1"]'))).toBe('Som nu (3. jan)');
      expect(clean(q('label[for="complianceReportsDateFormat-2"]'))).toBe('Navn på dag (fr 03.01)');
      expect(clean(q('label[for="complianceReportsDateFormat-3"]'))).toBe('dd.mm.åååå (03.01.2026)');
      expect(q<HTMLInputElement>('#complianceReportsOrientation-landscape').checked).toBe(true);
      expect(all<HTMLInputElement>('.complianceReportsContent input').map(i => [clean(i.parentElement), i.checked]))
        .toEqual([
          ['Nøgletal og mangler', true], ['Delkontroller (hvad, hvornår, af hvem)', true], ['Kommentarer og påmindelser', true],
          ['Afvigelser og opfølgning', true], ['Billedbilag med henvisning', true],
        ]);

      // One folder: only its controls (its subfolder's included); untick one.
      await choose('#complianceReportsFolder', 1);
      expect(ticked()).toEqual([[10, true], [11, true]]);
      await click('#complianceReportsTemplate-11');
      expect(ticked()).toEqual([[10, true], [11, false]]);

      await click('#complianceReportsPdfBtn');
      expect(service.render).toHaveBeenCalledWith({
        setId: 1, propertyIds: null, controlFolderId: 3, excludedTemplateIds: [11],
        periodKind: 1, periodYear: null, periodFrom: null, periodTo: null,
        dateFormat: 1, tableLayout: 1, orientation: 2, content: 31,
      });

      // Another set reads its form and starts over.
      await choose('#complianceReportsSet', 1);
      expect(service.getForm.mock.calls.at(-1)).toEqual([2]);
      expect(q<HTMLSelectElement>('#complianceReportsFolder').selectedIndex).toBe(0);
    } finally {
      saveAs.restore();
    }
  });

  it('shows "Byg rapport" beside a preview read from the server after a rest, and reads again only when the data choices change', async () => {
    await render();
    expect(clean(q('#complianceReportsForm h2'))).toContain('Byg rapport');
    expect(clean(q('#complianceReportsPreview .compliance-card__title'))).toContain('Forhåndsvisning');
    expect(service.preview).not.toHaveBeenCalled();

    await rest();
    expect(service.preview).toHaveBeenCalledTimes(1);
    expect(service.preview.mock.calls[0][0]).toMatchObject({setId: 1, propertyIds: null, excludedTemplateIds: [], content: 31});
    expect(clean(q('#complianceReportsPreview h3'))).toBe('Ejendom A – CHR 12345');
    // The figures are block divs: the markup drops the whitespace between them, so each is read on its own.
    expect(all('.complianceReportsPreviewFigures > div').map(clean)).toEqual(['Udført 1 / 2', 'Ikke udført 1']);
    expect(clean(q('.complianceReportsPreviewNotDone'))).toBe('Vandsystem · 1. feb.');
    expect(clean(q('.complianceReportsPreviewDeviations'))).toBe('3');
    // Dates in columns: a row per control, a column per date, initials where done.
    expect(all('.compliance-rap-doc__table thead th').map(clean)).toEqual(['', '3. jan.', '1. feb.']);
    expect(all('.complianceReportsPreviewRow td').map(clean)).toEqual(['Vandsystem', 'AB', '✗']);

    // Layout choices re-draw from the data already read.
    await click('#complianceReportsTable-rows');
    expect(all('.compliance-rap-doc__table thead th').map(clean)).toEqual(['', 'Vandsystem']);
    expect(all('.complianceReportsPreviewRow').map(r => Array.from(r.querySelectorAll('td')).map(clean))).toEqual([['3. jan.', 'AB'], ['1. feb.', '✗']]);
    await click('#complianceReportsDateFormat-3');
    expect(all('.complianceReportsPreviewRow td').map(clean)[0]).toBe('03.01.2026');
    await click('#complianceReportsOrientation-portrait');
    await rest();
    expect(service.preview).toHaveBeenCalledTimes(1);
    expect(q('.compliance-rap-doc').classList.contains('compliance-rap-doc--portrait')).toBe(true);

    // A data choice reads again.
    await click('#complianceReportsContent-2');
    await rest();
    expect(service.preview).toHaveBeenCalledTimes(2);
    expect(service.preview.mock.calls[1][0].content).toBe(29);
    expect(all('.compliance-rap-doc__table').length).toBe(0);
  });

  it('shows the server\'s reason when the preview is refused', async () => {
    service.preview.mockReturnValue(of({success: false, message: 'Ingen kontroller', model: null}));
    await render();
    await rest();
    expect(clean(q('#complianceReportsPreviewError'))).toBe('Ingen kontroller');
  });

  it('labels the PDF and archive buttons with their own spans beside aria-hidden icons', async () => {
    await render();
    expect(clean(q('#complianceReportsPdfLabel'))).toBe('Gem som PDF');
    expect(clean(q('#complianceReportsArchiveLabel'))).toBe('Gem i Arkivet');
    expect(q('#complianceReportsPdfBtn mat-icon').getAttribute('aria-hidden')).toBe('true');
    expect(q('#complianceReportsArchiveBtn mat-icon').getAttribute('aria-hidden')).toBe('true');
  });

  it('posts the chosen spec on Gem som PDF and saves the returned blob under its server name; disables the button in flight', async () => {
    const answer = new Subject<ControlReportFile>();
    service.render.mockReturnValue(answer);
    const saveAs = captureSaveAs();
    try {
      await render();
      await choose('#complianceReportsProperty', 1);
      await choose('#complianceReportsPeriod', 3);
      const from = q<HTMLInputElement>('#complianceReportsFrom');
      from.value = '2026-02-01';
      from.dispatchEvent(new Event('input'));
      const to = q<HTMLInputElement>('#complianceReportsTo');
      to.value = '2026-03-31';
      to.dispatchEvent(new Event('input'));
      await click('#complianceReportsTable-rows');
      await click('#complianceReportsDateFormat-3');
      await click('#complianceReportsOrientation-portrait');
      await click('#complianceReportsContent-16');

      await click('#complianceReportsPdfBtn');
      expect(service.render).toHaveBeenCalledTimes(1);
      expect(service.render).toHaveBeenCalledWith({
        setId: 1, propertyIds: [21], controlFolderId: null, excludedTemplateIds: [],
        periodKind: 3, periodYear: null, periodFrom: '2026-02-01', periodTo: '2026-03-31',
        dateFormat: 3, tableLayout: 2, orientation: 1, content: 15,
      });
      expect(q<HTMLButtonElement>('#complianceReportsPdfBtn').disabled).toBe(true);
      await click('#complianceReportsPdfBtn');
      expect(service.render).toHaveBeenCalledTimes(1);

      const blob = new Blob(['%PDF']);
      answer.next({blob, fileName: 'Kontrolrapport Miljøtilsyn – CHR 12345 – 01.02.2026-31.03.2026.pdf'});
      answer.complete();
      await settle();
      expect(saveAs.saveAs).toHaveBeenCalledWith(blob, 'Kontrolrapport Miljøtilsyn – CHR 12345 – 01.02.2026-31.03.2026.pdf');
      expect(q<HTMLButtonElement>('#complianceReportsPdfBtn').disabled).toBe(false);

      // A refusal shows the server's text as it comes, and the button is enabled again.
      service.render.mockReturnValue(throwError(() => ({status: 400, message: 'Perioden er ugyldig'})));
      await click('#complianceReportsPdfBtn');
      expect(clean(q('#complianceReportsError'))).toBe('Perioden er ugyldig');
      expect(q<HTMLButtonElement>('#complianceReportsPdfBtn').disabled).toBe(false);

      // A future Fra is not a period the server takes: nothing is posted.
      from.value = '2026-12-21';
      from.dispatchEvent(new Event('input'));
      await settle();
      expect(q<HTMLButtonElement>('#complianceReportsPdfBtn').disabled).toBe(true);
      expect(q<HTMLButtonElement>('#complianceReportsArchiveBtn').disabled).toBe(true);
    } finally {
      saveAs.restore();
    }
  });

  it('offers Opdater automatisk hver måned only for År til dato and the current calendar year', async () => {
    await render();
    expect(options('#complianceReportsPeriod'))
      .toEqual(['År til dato', 'Kalenderår 2026', 'Kalenderår 2025', 'Valgfri periode']);

    const offered: boolean[] = [];
    for (const index of [0, 1, 2, 3]) {
      // "Valgfri periode" starts from the period shown so far (Kalenderår 2025).
      await choose('#complianceReportsPeriod', index);
      await click('#complianceReportsArchiveBtn');
      const config = dialog.open.mock.calls.at(-1)![1];
      expect(dialog.open.mock.calls.at(-1)![0]).toBe(ComplianceReportSaveDialogComponent);
      offered.push(config.data.mayAutoUpdate);
    }
    expect(offered).toEqual([true, true, false, false]);
    expect(dialog.open.mock.calls.map(c => [c[1].data.spec.periodKind, c[1].data.spec.periodYear])).toEqual([
      [1, null], [2, 2026], [2, 2025], [3, null],
    ]);
  });

  it('counts the calendar year from Copenhagen\'s date: on New Year\'s Eve evening in New York it is already the new year', async () => {
    // 2026-12-31 18:30 in a browser at UTC-5 is 2027-01-01 00:30 in Copenhagen, where the server counts.
    vi.setSystemTime(new Date(Date.UTC(2026, 11, 31, 23, 30)));
    const restore = useFixedUtcOffset(-5);
    try {
      expect(new Date().getFullYear()).toBe(2026);
      await render();
      expect(options('#complianceReportsPeriod'))
        .toEqual(['År til dato', 'Kalenderår 2027', 'Kalenderår 2026', 'Valgfri periode']);

      await choose('#complianceReportsPeriod', 1);
      await click('#complianceReportsArchiveBtn');
      const data = dialog.open.mock.calls.at(-1)![1].data;
      expect([data.spec.periodKind, data.spec.periodYear, data.mayAutoUpdate]).toEqual([2, 2027, true]);

      // Valgfri periode starts from År til dato's days in Copenhagen: 1 January to today, both 2027.
      await choose('#complianceReportsPeriod', 0);
      await choose('#complianceReportsPeriod', 3);
      expect(q<HTMLInputElement>('#complianceReportsFrom').value).toBe('2027-01-01');
      expect(q<HTMLInputElement>('#complianceReportsTo').value).toBe('2027-01-01');
      expect(q<HTMLInputElement>('#complianceReportsFrom').max).toBe('2027-01-01');
    } finally {
      restore();
    }
  });

  it('adds the report the save dialog returns to Gemt i Arkivet', async () => {
    await render();
    expect(clean(q('#complianceSavedReportsTitle'))).toBe('Gemt i Arkivet (0)');

    dialogResult = structuredClone(SAVED);
    await click('#complianceReportsArchiveBtn');
    expect(clean(q('#complianceSavedReportsTitle'))).toBe('Gemt i Arkivet (1)');
    expect(clean(q('[data-report-id="9"] .complianceSavedReportName'))).toBe('Kontrolrapport 2026');

    // A cancelled dialog adds nothing.
    dialogResult = undefined;
    await click('#complianceReportsArchiveBtn');
    expect(clean(q('#complianceSavedReportsTitle'))).toBe('Gemt i Arkivet (1)');
  });
});
