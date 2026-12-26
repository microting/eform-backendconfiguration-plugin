import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {firstValueFrom, of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {AreaMatrixModel} from '../../models/compliance-area-matrix.models';
import {areaMatrixDraftStorageKey, setDraftCell} from '../../models/compliance-area-matrix-draft';
import {PropertyLocationKind} from '../../models/compliance-locations.models';
import {ComplianceAreaMatrixService} from '../../services/compliance-area-matrix.service';
import {ApproveTransferData} from '../approve-transfer-dialog/approve-transfer-dialog.component';
import {ComplianceAreaMatrixPageComponent} from './area-matrix-page.component';

const MATRIX: AreaMatrixModel = {
  types: [
    {id: 1, name: 'Farestald', kind: PropertyLocationKind.Stable, color: null, sortOrder: 1},
    {id: 3, name: 'Vaskerum', kind: PropertyLocationKind.Room, color: null, sortOrder: 1},
  ],
  rows: [
    {propertyId: 10, name: 'Hedegård', address: null, cells: {'1': 2}, untypedCount: 0},
    {propertyId: 11, name: 'Bakkegården', address: null, cells: {}, untypedCount: 0},
  ],
  total: 2,
  draftScope: 'abc123',
};
const KEY = areaMatrixDraftStorageKey('abc123');

describe('ComplianceAreaMatrixPageComponent, the draft (N3)', () => {
  let fixture: ComponentFixture<ComplianceAreaMatrixPageComponent>;
  let service: {get: ReturnType<typeof vi.fn>; apply: ReturnType<typeof vi.fn>; cell: ReturnType<typeof vi.fn>};
  let dialog: {open: ReturnType<typeof vi.fn>};
  let closeWith: unknown;

  beforeEach(() => {
    window.sessionStorage.clear();
    service = {
      get: vi.fn(() => of({success: true, message: '', model: structuredClone(MATRIX)})),
      apply: vi.fn(() => of({success: true, message: '', model: {added: 1, closed: 0, refused: [
        {propertyId: 10, typeId: 3, reason: 'AreaMatrixCountChanged', message: 'Antallet er ændret', detail: ''}],
        applied: [{propertyId: 11, typeId: 1, added: 1, closed: 0, note: ''}]}})),
      cell: vi.fn(),
    };
    closeWith = undefined;
    dialog = {open: vi.fn(() => ({afterClosed: () => of(closeWith)}))};
    TestBed.configureTestingModule({
      imports: [ComplianceAreaMatrixPageComponent, TranslateModule.forRoot()],
      providers: [provideRouter([]), {provide: MatDialog, useValue: dialog}],
    });
    TestBed.overrideComponent(ComplianceAreaMatrixPageComponent, {
      set: {providers: [{provide: ComplianceAreaMatrixService, useValue: service}]},
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    window.sessionStorage.clear();
    vi.restoreAllMocks();
  });

  function render(): void {
    fixture = TestBed.createComponent(ComplianceAreaMatrixPageComponent);
    detectChanges(fixture);
  }

  const el = (): HTMLElement => fixture.nativeElement;
  const text = (selector: string) => (el().querySelector(selector) as HTMLElement | null)?.textContent
    ?.replace(/\s+/g, ' ').trim() ?? null;
  const cell = (propertyId: number, typeId: number) =>
    el().querySelector(`#complianceAreaMatrixRow-${propertyId} .area-matrix-cell[data-type-id="${typeId}"]`) as HTMLElement;

  it('keeps a change in the tab under the user and tenant scope, and restores it', () => {
    render();
    expect(text('#complianceAreaMatrixDraftLead'))
      .toBe('Ændringerne er en kladde, indtil du trykker Godkend og overfør.');
    (cell(11, 1).querySelector('input') as HTMLInputElement).click();
    detectChanges(fixture);
    expect(JSON.parse(window.sessionStorage.getItem(KEY)!)['11|1'].targetCount).toBe(1);
    expect(text('#complianceDraftBarTotals')).toContain('+1 · −0 i kladden på 1 ejendomme');

    fixture.destroy();
    render();
    expect(cell(11, 1).textContent!.trim(), 'restored after a reload').toBe('1');
  });

  it('opens the cell dialog instead of clearing a cell of 2 or more (E3)', () => {
    render();
    (cell(10, 1).querySelector('input') as HTMLInputElement).click();
    expect(dialog.open).toHaveBeenCalledTimes(1);
    expect(dialog.open.mock.calls[0][1].data).toMatchObject({propertyId: 10, typeId: 1, currentCount: 2});
    expect(window.sessionStorage.getItem(KEY)).toBeNull();
  });

  it('hides a category with its chip, never the last one', () => {
    render();
    (el().querySelector(`#complianceAreaMatrixChip-${PropertyLocationKind.Room}`) as HTMLButtonElement).click();
    detectChanges(fixture);
    expect(el().querySelector('#complianceAreaMatrixType-3')).toBeNull();
    (el().querySelector(`#complianceAreaMatrixChip-${PropertyLocationKind.Stable}`) as HTMLButtonElement).click();
    detectChanges(fixture);
    expect(el().querySelector('#complianceAreaMatrixType-1')).not.toBeNull();
  });

  it('says how many cells of 2 or more a column clear left alone', () => {
    render();
    fixture.componentInstance.onColumnToggle(MATRIX.types[0]);
    fixture.componentInstance.onColumnToggle(MATRIX.types[0]);
    detectChanges(fixture);
    expect(text('#complianceAreaMatrixSkipped'))
      .toBe('1 celler med 2 eller flere områder er ikke ændret. Vælg i cellen, hvilke der skal afsluttes.');
  });

  it('approves through the shared dialog: sends the changes once, clears the draft and reads the matrix again', async () => {
    window.sessionStorage.setItem(KEY, JSON.stringify(
      setDraftCell(setDraftCell({}, MATRIX.rows[1], MATRIX.types[0], 1), MATRIX.rows[0], MATRIX.types[1], 1)));
    closeWith = true;
    render();
    (el().querySelector('#complianceDraftBarApprove') as HTMLButtonElement).click();
    const data: ApproveTransferData = dialog.open.mock.calls[0][1].data;
    expect(data.groups.map(g => g.title)).toEqual(['Bakkegården', 'Hedegård']);
    expect(service.get).toHaveBeenCalledTimes(2);

    const outcome = await firstValueFrom(data.apply());
    expect(service.apply).toHaveBeenCalledWith([
      {propertyId: 10, typeId: 3, targetCount: 1, expectedCount: 0, closeLocationIds: null},
      {propertyId: 11, typeId: 1, targetCount: 1, expectedCount: 0, closeLocationIds: null},
    ]);
    expect(outcome.refused).toEqual([{title: 'Hedegård', label: 'Vaskerum', message: 'Antallet er ændret'}]);
    expect(window.sessionStorage.getItem(KEY)).toBeNull();
    expect(fixture.componentInstance.draft).toEqual({});
  });

  it('drops a stored draft that does not parse', () => {
    window.sessionStorage.setItem(KEY, JSON.stringify({'1|1': {propertyId: 'x'}}));
    render();
    expect(fixture.componentInstance.draft).toEqual({});
    expect(window.sessionStorage.getItem(KEY)).toBeNull();
  });
});
