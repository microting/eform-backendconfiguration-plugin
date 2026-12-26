import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {AreaMatrixRowModel, AreaMatrixTypeModel} from '../../models/compliance-area-matrix.models';
import {setDraftCell} from '../../models/compliance-area-matrix-draft';
import {PropertyLocationKind} from '../../models/compliance-locations.models';
import {AreaMatrixCellEvent, ComplianceAreaMatrixComponent} from './area-matrix.component';

const TYPES: AreaMatrixTypeModel[] = [
  {id: 1, name: 'Farestald', kind: PropertyLocationKind.Stable, color: null, sortOrder: 1},
  {id: 3, name: 'Vaskerum', kind: PropertyLocationKind.Room, color: null, sortOrder: 1},
];
const ROWS: AreaMatrixRowModel[] = [
  {propertyId: 10, name: 'Hedegård', address: null, cells: {'1': 2, '3': 1}, untypedCount: 0},
  {propertyId: 11, name: 'Bakkegården', address: null, cells: {}, untypedCount: 0},
];

describe('ComplianceAreaMatrixComponent, editable (N3)', () => {
  let fixture: ComponentFixture<ComplianceAreaMatrixComponent>;

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [ComplianceAreaMatrixComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceAreaMatrixComponent);
    fixture.componentRef.setInput('types', TYPES);
    fixture.componentRef.setInput('rows', ROWS);
    fixture.componentRef.setInput('editable', true);
    fixture.componentRef.setInput('draft', setDraftCell(setDraftCell({}, ROWS[1], TYPES[0], 1), ROWS[0], TYPES[1], 0));
    detectChanges(fixture);
  });

  afterEach(() => fixture?.destroy());

  const el = (): HTMLElement => fixture.nativeElement;
  const cell = (propertyId: number, typeId: number) =>
    el().querySelector(`#complianceAreaMatrixRow-${propertyId} .area-matrix-cell[data-type-id="${typeId}"]`) as HTMLElement;

  it("shows the draft's count as text, a tick for every count above 0, and marks adds and closes", () => {
    expect(cell(10, 1).textContent!.trim()).toBe('2');
    expect((cell(10, 1).querySelector('input') as HTMLInputElement).checked).toBe(true);
    expect(cell(10, 3).textContent!.trim()).toBe('');
    expect(cell(10, 3).getAttribute('data-change')).toBe('remove');
    expect(cell(11, 1).textContent!.trim()).toBe('1');
    expect(cell(11, 1).getAttribute('data-change')).toBe('add');
    expect(cell(11, 3).getAttribute('data-change')).toBeNull();
  });

  it('emits the tick, the count, the column and the row copy', () => {
    const events: string[] = [];
    const name = (e: AreaMatrixCellEvent) => `${e.row.propertyId}|${e.type.id}`;
    fixture.componentInstance.cellToggle.subscribe(e => events.push(`toggle ${name(e)}`));
    fixture.componentInstance.cellOpen.subscribe(e => events.push(`open ${name(e)}`));
    fixture.componentInstance.columnToggle.subscribe(t => events.push(`column ${t.id}`));
    fixture.componentInstance.rowCopy.subscribe(r => events.push(`copy ${r.propertyId}`));
    (cell(11, 3).querySelector('input') as HTMLInputElement).click();
    (cell(10, 1).querySelector('.area-matrix-count') as HTMLButtonElement).click();
    (el().querySelector('#complianceAreaMatrixType-3') as HTMLElement).click();
    (el().querySelector('#complianceAreaMatrixCopy-10') as HTMLButtonElement).click();
    expect(events).toEqual(['toggle 11|3', 'open 10|1', 'column 3', 'copy 10']);
  });

  it('keeps the box as the draft says when a click changes nothing (the cell dialog case)', () => {
    const box = cell(10, 1).querySelector('input') as HTMLInputElement;
    box.click();
    detectChanges(fixture);
    expect(box.checked).toBe(true);
    fixture.componentRef.setInput('draft', setDraftCell({}, ROWS[0], TYPES[0], 0, [1, 2]));
    detectChanges(fixture);
    expect(box.checked, 'and follows the draft once it changes').toBe(false);
  });
});
