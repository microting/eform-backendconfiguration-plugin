import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceAreaMatrixService} from '../../services/compliance-area-matrix.service';
import {AreaMatrixCellDialogData, ComplianceAreaMatrixCellDialogComponent} from './area-matrix-cell-dialog.component';

describe('ComplianceAreaMatrixCellDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceAreaMatrixCellDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};
  let cell: ReturnType<typeof vi.fn>;

  function render(overrides: Partial<AreaMatrixCellDialogData> = {},
                  areas = [{id: 5, name: 'Slagtesvin'}, {id: 6, name: 'Slagtesvin 2'}]): void {
    cell = vi.fn(() => of({success: true, message: '', model: areas}));
    const data: AreaMatrixCellDialogData = {
      service: {cell} as unknown as ComplianceAreaMatrixService, propertyId: 10, typeId: 1, propertyName: 'Hedegård',
      typeName: 'Slagtesvin', currentCount: 2, targetCount: 2, closeLocationIds: [], ...overrides,
    };
    TestBed.configureTestingModule({
      imports: [ComplianceAreaMatrixCellDialogComponent, TranslateModule.forRoot()],
      providers: [{provide: MatDialogRef, useValue: dialogRef}, {provide: MAT_DIALOG_DATA, useValue: data}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceAreaMatrixCellDialogComponent);
    detectChanges(fixture);
  }

  beforeEach(() => {
    dialogRef = {close: vi.fn()};
  });

  afterEach(() => fixture?.destroy());

  const el = (): HTMLElement => fixture.nativeElement;
  const click = (selector: string) => {
    (el().querySelector(selector) as HTMLElement).click();
    detectChanges(fixture);
  };

  it("lists the cell's areas and closes the one ticked", () => {
    render();
    expect(cell).toHaveBeenCalledWith(10, 1);
    expect(Array.from(el().querySelectorAll('.area-matrix-cell-area-name')).map(x => x.textContent))
      .toEqual(['Slagtesvin', 'Slagtesvin 2']);
    click('#complianceAreaMatrixCellClose-6');
    expect((el().querySelector('#complianceAreaMatrixCellMore') as HTMLButtonElement).disabled,
      'no add while an area closes').toBe(true);
    click('#complianceAreaMatrixCellDone');
    expect(dialogRef.close).toHaveBeenCalledWith({targetCount: 1, closeLocationIds: [6]});
  });

  it('adds new areas, never more than 20 in the cell', () => {
    render({currentCount: 19, targetCount: 19}, Array.from({length: 19}, (_, i) => ({id: i + 1, name: `S ${i}`})));
    click('#complianceAreaMatrixCellMore');
    click('#complianceAreaMatrixCellMore');
    expect(el().querySelector('#complianceAreaMatrixCellAdding')!.textContent).toBe('1');
    expect((el().querySelector('#complianceAreaMatrixCellClose-1') as HTMLInputElement).disabled).toBe(true);
    click('#complianceAreaMatrixCellDone');
    expect(dialogRef.close).toHaveBeenCalledWith({targetCount: 20, closeLocationIds: []});
  });

  it('refuses a choice when the cell changed after the matrix was read', () => {
    render({currentCount: 1, targetCount: 1});
    expect(el().querySelector('#complianceAreaMatrixCellChanged')).not.toBeNull();
    expect((el().querySelector('#complianceAreaMatrixCellDone') as HTMLButtonElement).disabled).toBe(true);
  });
});
