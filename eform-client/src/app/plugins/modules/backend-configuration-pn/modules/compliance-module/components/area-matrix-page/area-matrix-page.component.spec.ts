import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Subject, of} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {AreaMatrixModel} from '../../models/compliance-area-matrix.models';
import {PropertyLocationKind} from '../../models/compliance-locations.models';
import {ComplianceAreaMatrixService} from '../../services/compliance-area-matrix.service';
import {AREA_MATRIX_SEARCH_DEBOUNCE_MS, ComplianceAreaMatrixPageComponent} from './area-matrix-page.component';

const MATRIX: AreaMatrixModel = {
  types: [{id: 1, name: 'Farestald', kind: PropertyLocationKind.Stable, color: null, sortOrder: 1}],
  rows: [{propertyId: 10, name: 'Hedegård', address: null, cells: {'1': 1}, untypedCount: 0}],
  total: 1,
};

describe('ComplianceAreaMatrixPageComponent', () => {
  let fixture: ComponentFixture<ComplianceAreaMatrixPageComponent>;
  let service: {get: ReturnType<typeof vi.fn>};
  let answer: AreaMatrixModel;

  beforeEach(() => {
    answer = structuredClone(MATRIX);
    service = {get: vi.fn(() => of({success: true, message: '', model: answer}))};
    TestBed.configureTestingModule({
      imports: [ComplianceAreaMatrixPageComponent, TranslateModule.forRoot()],
      providers: [provideRouter([])],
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
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  function render(): void {
    fixture = TestBed.createComponent(ComplianceAreaMatrixPageComponent);
    detectChanges(fixture);
  }

  const el = (): HTMLElement => fixture.nativeElement;
  const text = (selector: string) => (el().querySelector(selector) as HTMLElement | null)?.textContent?.trim() ?? null;

  it('loads page 0 of 200 and shows the matrix, the breadcrumb and "Viser 1–1 af 1"', () => {
    render();
    expect(service.get).toHaveBeenCalledWith({search: '', page: 0, pageSize: 200});
    expect(text('#complianceAreaMatrixTitle')).toBe('Opsætning ejendomme');
    expect(el().querySelector('app-compliance-area-matrix')).not.toBeNull();
    expect(text('#complianceAreaMatrixShown')).toBe('1 af 1 ejendomme');
    expect(el().querySelector('#complianceAreaMatrixPaging')).toBeNull();
    expect(el().querySelector('#complianceAreaMatrixTypesLink')!.getAttribute('href'))
      .toBe('/plugins/backend-configuration-pn/compliance-module/areas?tab=types');
  });

  it('says so when there are no types, and still lists the properties', () => {
    answer.types = [];
    render();
    expect(text('#complianceAreaMatrixNoTypes'))
      .toBe('Der er ingen områdetyper endnu. Opret dem i Ejendomme › Områder.');
    expect(el().querySelector('app-compliance-area-matrix')).not.toBeNull();
  });

  it('says there are no properties, or that none match the search', () => {
    vi.useFakeTimers();
    answer.rows = [];
    answer.total = 0;
    render();
    expect(text('#complianceAreaMatrixEmpty')).toBe('Der er ingen ejendomme.');

    fixture.componentInstance.onSearchChange('xyz');
    vi.advanceTimersByTime(AREA_MATRIX_SEARCH_DEBOUNCE_MS);
    detectChanges(fixture);
    expect(text('#complianceAreaMatrixEmpty')).toBe('Ingen ejendomme matcher søgningen.');
  });

  it('reloads from page 0 once the search pauses, and not for a search that only adds spaces', () => {
    vi.useFakeTimers();
    answer.total = 450;
    render();
    fixture.componentInstance.goToPage(2);
    expect(service.get).toHaveBeenLastCalledWith({search: '', page: 2, pageSize: 200});

    fixture.componentInstance.onSearchChange(' Hede');
    vi.advanceTimersByTime(AREA_MATRIX_SEARCH_DEBOUNCE_MS - 1);
    expect(service.get).toHaveBeenCalledTimes(2);
    vi.advanceTimersByTime(1);
    expect(service.get).toHaveBeenLastCalledWith({search: 'Hede', page: 0, pageSize: 200});

    fixture.componentInstance.onSearchChange('Hede  ');
    vi.advanceTimersByTime(AREA_MATRIX_SEARCH_DEBOUNCE_MS);
    expect(service.get).toHaveBeenCalledTimes(3);
  });

  it('pages with Forrige and Næste when there is more than one page', () => {
    answer.total = 450;
    render();
    expect(text('#complianceAreaMatrixPaging span')).toBe('Side 1 af 3');
    expect((el().querySelector('#complianceAreaMatrixPrevious') as HTMLButtonElement).disabled).toBe(true);
    (el().querySelector('#complianceAreaMatrixNext') as HTMLButtonElement).click();
    detectChanges(fixture);
    expect(service.get).toHaveBeenLastCalledWith({search: '', page: 1, pageSize: 200});
    expect(text('#complianceAreaMatrixPaging span')).toBe('Side 2 af 3');
  });

  it('shows the load error for a refusal without a reason, and keeps the last matrix', () => {
    answer.total = 450;
    render();
    service.get.mockReturnValueOnce(of({success: false, message: ''}));
    fixture.componentInstance.goToPage(1);
    detectChanges(fixture);
    expect(text('#complianceAreaMatrixError')).toBe('Opsætningen kunne ikke hentes');
    expect(el().querySelector('app-compliance-area-matrix')).not.toBeNull();
    expect(text('#complianceAreaMatrixPaging span'), 'back on the page the rows are').toBe('Side 1 af 3');
  });

  it('marks a search as loaded with the text it was sent with, so a later search still reloads', () => {
    vi.useFakeTimers();
    render();
    const pending = new Subject<OperationDataResult<AreaMatrixModel>>();
    service.get.mockReturnValueOnce(pending);
    fixture.componentInstance.onSearchChange('ab');
    vi.advanceTimersByTime(AREA_MATRIX_SEARCH_DEBOUNCE_MS);
    fixture.componentInstance.onSearchChange('abc');
    pending.next({success: true, message: '', model: answer});
    pending.complete();
    expect(fixture.componentInstance.loadedSearch).toBe('ab');
    vi.advanceTimersByTime(AREA_MATRIX_SEARCH_DEBOUNCE_MS);
    expect(service.get).toHaveBeenLastCalledWith({search: 'abc', page: 0, pageSize: 200});
  });
});
