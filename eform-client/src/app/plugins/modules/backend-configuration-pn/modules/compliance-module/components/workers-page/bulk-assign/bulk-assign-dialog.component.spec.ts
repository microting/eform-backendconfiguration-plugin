import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {
  WorkerBulkKind, WorkerBulkWorkerResultModel, WorkerCoverageModel, WorkerListRow,
} from '../../../models/compliance-workers.models';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {ComplianceWorkerBulkAssignDialogComponent, WorkerBulkDialogData} from './bulk-assign-dialog.component';

const ROWS = [
  {siteId: 42, firstName: 'Mette', lastName: 'Lund'},
  {siteId: 43, firstName: 'Ivan', lastName: 'Petrenko'},
] as WorkerListRow[];
const COVERAGE: WorkerCoverageModel = {
  gaps: [{
    propertyId: 3, propertyName: 'Hedegård', tagId: 7, tagName: 'Foder', kind: 'required', openCount: 2, rollouts: 0,
  }],
  candidates: [{siteId: 11, name: 'Anna Berg', propertyIds: [3]}],
};
const OK = (results: WorkerBulkWorkerResultModel[] = ROWS.map(r => ({siteId: r.siteId, name: r.firstName, success: true}))) =>
  of({success: true, message: '', model: {results}});

/** R13: "Tildel ejendom / gruppe / sprog til ‹n› medarbejdere", one dialog for the three bulk calls. */
describe('ComplianceWorkerBulkAssignDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceWorkerBulkAssignDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};
  let service: Record<string, ReturnType<typeof vi.fn>>;

  async function render(kind: WorkerBulkKind, rows = ROWS): Promise<void> {
    dialogRef = {close: vi.fn()};
    service = {
      bulkProperties: vi.fn(() => OK()),
      bulkGroups: vi.fn(() => OK()),
      bulkLanguage: vi.fn(() => OK()),
    };
    const data: WorkerBulkDialogData = {
      kind, rows,
      properties: [{id: 3, name: 'Hedegård'}, {id: 4, name: 'Skovly'}],
      tags: [{id: 7, name: 'Foder'}, {id: 8, name: 'Gylle'}],
      languages: [{languageCode: 'da', name: 'Danish'}, {languageCode: 'uk-UA', name: 'Ukrainian'}],
    } as WorkerBulkDialogData;
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerBulkAssignDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: data},
        {provide: ComplianceWorkersService, useValue: service},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceWorkerBulkAssignDialogComponent);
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
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  async function click(selector: string): Promise<void> {
    q<HTMLElement>(selector)!.click();
    await settle();
  }

  it('Tildel ejendom: Tilføj adgang by default, posts the chosen properties and closes with Skallen\'s text', async () => {
    await render('properties');

    expect(text('#complianceWorkerBulkTitle')).toBe('Tildel ejendom til 2 medarbejdere');
    expect(q<HTMLInputElement>('#complianceWorkerBulkMode-add')!.checked).toBe(true);
    expect(q('#complianceWorkerBulkMode-remove')).toBeNull();
    expect(text('#complianceWorkerBulkNames')).toBe('Mette Lund, Ivan Petrenko');
    await click('#complianceWorkerBulkOption-3');
    await click('#complianceWorkerBulkSaveBtn');

    expect(service.bulkProperties).toHaveBeenCalledWith({siteIds: [42, 43], propertyIds: [3], mode: 'add'});
    expect(dialogRef.close).toHaveBeenCalledWith({
      message: '2 medarbejdere har fået adgang til Hedegård.', failures: [],
    });
  });

  it('Erstat adgang sends replace and says "har nu kun adgang til"', async () => {
    await render('properties');
    await click('#complianceWorkerBulkMode-replace');
    await click('#complianceWorkerBulkOption-4');
    await click('#complianceWorkerBulkSaveBtn');

    expect(service.bulkProperties).toHaveBeenCalledWith({siteIds: [42, 43], propertyIds: [4], mode: 'replace'});
    expect(dialogRef.close.mock.calls[0][0].message).toBe('2 medarbejdere har nu kun adgang til Skovly.');
  });

  it('nothing chosen shows the error and posts nothing', async () => {
    await render('groups');
    await click('#complianceWorkerBulkSaveBtn');

    expect(text('#complianceWorkerBulkError')).toBe('Vælg mindst én gruppe.');
    expect(service.bulkGroups).not.toHaveBeenCalled();
  });

  it('Tildel gruppe offers Tilføj, Erstat and Fjern, without "(hold bevares)"', async () => {
    await render('groups');

    expect(text('#complianceWorkerBulkTitle')).toBe('Tildel grupper til 2 medarbejdere');
    expect(Array.from(fixture.nativeElement.querySelectorAll('#complianceWorkerBulkModes label'))
      .map((l: any) => l.textContent.trim().replace(/\s+/g, ' '))).toEqual([
      'Tilføj · de beholder de grupper, de er i i forvejen',
      'Erstat · de er kun i de valgte grupper',
      'Fjern · de tages ud af de valgte grupper',
    ]);
    expect(text('#complianceWorkerBulkDialog')).not.toContain('hold bevares');
    await click('#complianceWorkerBulkMode-remove');
    await click('#complianceWorkerBulkOption-7');
    await click('#complianceWorkerBulkSaveBtn');

    expect(service.bulkGroups).toHaveBeenCalledWith({siteIds: [42, 43], tagIds: [7], mode: 'remove'});
    expect(dialogRef.close.mock.calls[0][0].message).toBe('2 medarbejdere er taget ud af Foder.');
  });

  it('a coverage refusal shows the takeover step, then posts again with the takeover', async () => {
    await render('groups');
    service.bulkGroups
      .mockReturnValueOnce(of({success: false, message: '', model: {results: [], coverage: COVERAGE}}));
    await click('#complianceWorkerBulkMode-replace');
    await click('#complianceWorkerBulkOption-8');
    await click('#complianceWorkerBulkSaveBtn');

    expect(q('#complianceWorkerBulkDialog')).toBeNull();
    expect(text('#complianceWorkerTakeoverTitle')).toBe('Vælg, hvem der overtager');
    expect(text('#complianceWorkerTakeoverSaveBtn')).toBe('Overtag og gem');
    const select = q<HTMLSelectElement>('#complianceWorkerTakeoverSelect-3-7')!;
    select.selectedIndex = 1;
    select.dispatchEvent(new Event('change'));
    await settle();
    await click('#complianceWorkerTakeoverSaveBtn');

    expect(service.bulkGroups).toHaveBeenLastCalledWith({
      siteIds: [42, 43], tagIds: [8], mode: 'replace',
      takeovers: [{propertyId: 3, tagId: 7, successorSiteId: 11}], skipMiljoeteam: false,
    });
    expect(dialogRef.close.mock.calls[0][0].message).toBe('2 medarbejdere er nu kun i Gylle.');
  });

  it('"Tilbage" from the takeover step returns to the form with the choices', async () => {
    await render('groups');
    service.bulkGroups
      .mockReturnValueOnce(of({success: false, message: '', model: {results: [], coverage: COVERAGE}}));
    await click('#complianceWorkerBulkOption-8');
    await click('#complianceWorkerBulkSaveBtn');
    await click('#complianceWorkerTakeoverBackBtn');

    expect(q<HTMLInputElement>('#complianceWorkerBulkOption-8')!.checked).toBe(true);
  });

  it('a refusal naming workers shows its reason and stays open', async () => {
    await render('properties');
    service.bulkProperties.mockReturnValueOnce(of({
      success: false, message: 'Medarbejderen er tildelt opgaver på ejendommen',
      model: {results: [{siteId: 42, name: 'Mette Lund', success: false}]},
    }));
    await click('#complianceWorkerBulkOption-3');
    await click('#complianceWorkerBulkSaveBtn');

    expect(text('#complianceWorkerBulkError')).toBe('Medarbejderen er tildelt opgaver på ejendommen');
    expect(dialogRef.close).not.toHaveBeenCalled();
  });

  it('Tildel sprog posts the language and lists the failed workers', async () => {
    await render('language');
    service.bulkLanguage.mockReturnValueOnce(OK([
      {siteId: 42, name: 'Mette Lund', success: true},
      {siteId: 43, name: 'Ivan Petrenko', success: false, message: 'Ikke gemt'},
    ]));
    const select = q<HTMLSelectElement>('#complianceWorkerBulkLanguageSelect')!;
    select.selectedIndex = 1;
    select.dispatchEvent(new Event('change'));
    await settle();
    await click('#complianceWorkerBulkSaveBtn');

    expect(service.bulkLanguage).toHaveBeenCalledWith({siteIds: [42, 43], languageCode: 'uk-UA'});
    expect(dialogRef.close).toHaveBeenCalledWith({
      message: '1 medarbejdere har nu sproget Ukrainian (uk-UA).',
      failures: [{siteId: 43, name: 'Ivan Petrenko', success: false, message: 'Ikke gemt'}],
    });
  });

  it('lists ten names, then "og ‹n› mere"', async () => {
    const many = Array.from({length: 12}, (_, i) => ({siteId: i, firstName: `P${i}`, lastName: 'X'}) as WorkerListRow);
    await render('language', many);

    expect(text('#complianceWorkerBulkNames')).toBe(
      'P0 X, P1 X, P2 X, P3 X, P4 X, P5 X, P6 X, P7 X, P8 X, P9 X og 2 mere');
  });
});
