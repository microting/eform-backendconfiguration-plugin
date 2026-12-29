import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {AREA_MATRIX_PAGE_SIZE, AreaMatrixModel} from '../../models/compliance-area-matrix.models';
import {PropertyLocationKind} from '../../models/compliance-locations.models';
import {ComplianceAreaMatrixService} from '../../services/compliance-area-matrix.service';
import {ComplianceAreaMatrixPageComponent} from './area-matrix-page.component';

const MATRIX: AreaMatrixModel = {
  types: [{id: 1, name: 'Farestald', kind: PropertyLocationKind.Stable, color: '#0b57d0', sortOrder: 1}],
  rows: [
    {propertyId: 10, name: 'Hedegård', address: null, cells: {'1': 1}, untypedCount: 0},
    {propertyId: 11, name: 'Bakkegården', address: null, cells: {}, untypedCount: 0},
  ],
  total: 2,
  draftScope: 'em6',
};

describe('ComplianceAreaMatrixPageComponent, toolbar, title summary and bar (EM-6)', () => {
  let fixture: ComponentFixture<ComplianceAreaMatrixPageComponent>;
  let model: AreaMatrixModel;
  let dialog: {open: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    window.sessionStorage.clear();
    model = structuredClone(MATRIX);
    dialog = {open: vi.fn(() => ({afterClosed: () => of(undefined)}))};
    TestBed.configureTestingModule({
      imports: [ComplianceAreaMatrixPageComponent, TranslateModule.forRoot()],
      providers: [provideRouter([]), {provide: MatDialog, useValue: dialog}],
    });
    TestBed.overrideComponent(ComplianceAreaMatrixPageComponent, {
      set: {providers: [{provide: ComplianceAreaMatrixService, useValue: {
        get: vi.fn(() => of({success: true, message: '', model: structuredClone(model)})), apply: vi.fn(), cell: vi.fn(),
      }}]},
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

  it('has a placeholder search without a label and "x af y ejendomme" on one page', () => {
    render();
    const search = el().querySelector('#complianceAreaMatrixSearch') as HTMLInputElement;
    expect(el().querySelector('label[for="complianceAreaMatrixSearch"]')).toBeNull();
    expect(search.getAttribute('aria-label')).toBe('Søg');
    expect(search.placeholder).toBeTruthy();
    expect(text('#complianceAreaMatrixShown')).toBe('2 af 2 ejendomme');
  });

  it('keeps "Viser x–y af n" when there is more than one page', () => {
    model.total = AREA_MATRIX_PAGE_SIZE + 1;
    render();
    expect(text('#complianceAreaMatrixShown')).toBe(`Viser 1–2 af ${AREA_MATRIX_PAGE_SIZE + 1}`);
  });

  it('shows "+n · −m i kladden" and Godkend og overfør by the title only while the draft has changes', () => {
    render();
    expect(el().querySelector('#complianceAreaMatrixDraftSummary')).toBeNull();
    (el().querySelector('#complianceAreaMatrixRow-11 .area-matrix-cell input') as HTMLInputElement).click();
    (el().querySelector('#complianceAreaMatrixRow-10 .area-matrix-cell input') as HTMLInputElement).click();
    detectChanges(fixture);
    expect(text('#complianceAreaMatrixDraftSummary')).toBe('+1 · −1 i kladden Godkend og overfør');
    expect(text('#complianceDraftBarTotals')).toBe('+1 · −1 på 2 ejendomme · kladde, ikke overført endnu');
    (el().querySelector('#complianceAreaMatrixDraftSummaryApprove') as HTMLButtonElement).click();
    expect(dialog.open, 'the same approve dialog as the bar').toHaveBeenCalledTimes(1);
  });

  it('puts the bar after the card, as the sticky .compliance-draft-bar, and the copy icon without the old button style', () => {
    render();
    const bar = el().querySelector('app-compliance-draft-bar') as HTMLElement;
    expect(bar.classList).toContain('compliance-draft-bar');
    expect(bar.closest('mat-card'), 'outside the card, so it can stick to the page bottom').toBeNull();
    expect(el().querySelector('#complianceAreaMatrix')!.classList).toContain('compliance-setup-frame');
    const copy = el().querySelector('#complianceAreaMatrixCopy-10') as HTMLElement;
    expect(copy.classList).toContain('compliance-setup-copy');
    expect(copy.classList).not.toContain('btn-icon');
  });
});
