import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {AreaMatrixRowModel, AreaMatrixTypeModel} from '../../models/compliance-area-matrix.models';
import {PropertyLocationKind} from '../../models/compliance-locations.models';
import {ComplianceAreaMatrixComponent} from './area-matrix.component';

const TYPES: AreaMatrixTypeModel[] = [
  {id: 1, name: 'Farestald', kind: PropertyLocationKind.Stable, color: '#d04d4d', sortOrder: 1},
  {id: 2, name: 'Slagtesvin', kind: PropertyLocationKind.Stable, color: null, sortOrder: 2},
  {id: 3, name: 'Vaskerum', kind: PropertyLocationKind.Room, color: null, sortOrder: 1},
];
const ROWS: AreaMatrixRowModel[] = [
  {propertyId: 10, name: 'Hedegård', address: 'Hedevej 1, 7400 Herning', cells: {'1': 1, '2': 2}, untypedCount: 3},
  {propertyId: 11, name: 'Bakkegården', address: 'Bakkegården', cells: {}, untypedCount: 0},
];

describe('ComplianceAreaMatrixComponent', () => {
  let fixture: ComponentFixture<ComplianceAreaMatrixComponent>;

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [ComplianceAreaMatrixComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceAreaMatrixComponent);
    fixture.componentRef.setInput('types', TYPES);
    fixture.componentRef.setInput('rows', ROWS);
    detectChanges(fixture);
  });

  afterEach(() => fixture?.destroy());

  const el = (): HTMLElement => fixture.nativeElement;
  const texts = (selector: string, root: ParentNode = el()) =>
    Array.from(root.querySelectorAll(selector)).map(x => (x as HTMLElement).textContent!.trim());

  it('groups the columns under Stalde and Rum, with a colour dot only on a type that has a colour', () => {
    expect(texts('.area-matrix-group')).toEqual(['Stalde', 'Rum']);
    expect(el().querySelector('#complianceAreaMatrixGroup-1')!.getAttribute('colspan')).toBe('2');
    expect(texts('.area-matrix-type-name')).toEqual(['Farestald', 'Slagtesvin', 'Vaskerum']);
    expect(el().querySelectorAll('#complianceAreaMatrixType-1 .area-matrix-dot')).toHaveLength(1);
    expect(el().querySelectorAll('#complianceAreaMatrixType-2 .area-matrix-dot')).toHaveLength(0);
    expect(texts('#complianceAreaMatrixUntypedHeader')).toEqual(['Uden type']);
  });

  it('shows a count per cell, empty for 0, and "+n uden type" only above 0', () => {
    const first = el().querySelector('#complianceAreaMatrixRow-10')!;
    expect(texts('.area-matrix-cell', first)).toEqual(['1', '2', '']);
    expect(texts('.area-matrix-untyped', first)).toEqual(['+3 uden type']);
    const second = el().querySelector('#complianceAreaMatrixRow-11')!;
    expect(texts('.area-matrix-cell', second)).toEqual(['', '', '']);
    expect(texts('.area-matrix-untyped', second)).toEqual(['']);
  });

  it('shows the address under the name only when it differs from the name', () => {
    expect(texts('#complianceAreaMatrixRow-10 .area-matrix-address')).toEqual(['Hedevej 1, 7400 Herning']);
    expect(texts('#complianceAreaMatrixRow-11 .area-matrix-address')).toEqual([]);
  });
});
