import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Observable, of} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {LogbookPlacementModel} from '../../models/compliance-logbooks.models';
import {ComplianceLogbooksService} from '../../services/compliance-logbooks.service';
import {ComplianceLogbookPlacementsDialogComponent} from './logbook-placements-dialog.component';

const PLACEMENTS: LogbookPlacementModel[] = [
  {propertyId: 1, propertyName: 'Nordgården', placed: true, entryCount: 3},
  {propertyId: 2, propertyName: 'Sydgården', placed: false, entryCount: 0},
  {propertyId: 3, propertyName: 'Østgården', placed: true, entryCount: 0},
];

/** Roadmap L3: placing a logbook on properties. */
describe('ComplianceLogbookPlacementsDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceLogbookPlacementsDialogComponent>;
  let close: ReturnType<typeof vi.fn>;
  let getPlacements: ReturnType<typeof vi.fn>;
  let updatePlacements: ReturnType<typeof vi.fn>;

  function render(update: Observable<OperationDataResult<LogbookPlacementModel[]>> =
                    of({success: true, message: '', model: []})): void {
    close = vi.fn();
    getPlacements = vi.fn(() => of({success: true, message: '', model: structuredClone(PLACEMENTS)}));
    updatePlacements = vi.fn(() => update);
    TestBed.configureTestingModule({
      imports: [ComplianceLogbookPlacementsDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MAT_DIALOG_DATA, useValue: {templateId: 7, name: 'Skadedyr'}},
        {provide: MatDialogRef, useValue: {close}},
        {provide: ComplianceLogbooksService, useValue: {getPlacements, updatePlacements}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceLogbookPlacementsDialogComponent);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string): string => q(selector)!.textContent!.replace(/\s+/g, ' ').trim();
  const box = (propertyId: number) => q<HTMLInputElement>(`#complianceLogbookPlacement-${propertyId}-input`)!;

  function untick(propertyId: number): void {
    box(propertyId).click();
    detectChanges(fixture);
  }

  it('reads the placements: a tick where the logbook is, and the entries per property', () => {
    render();

    expect(getPlacements).toHaveBeenCalledWith(7);
    expect(text('#complianceLogbookPlacementsTitle')).toBe('Læg "Skadedyr" på ejendomme');
    expect([1, 2, 3].map(id => box(id).checked)).toEqual([true, false, true]);
    expect(text('#complianceLogbookPlacementEntries-1')).toBe('3 registreringer');
    expect(q('[id^="complianceLogbookPlacementWarning-"]')).toBeNull();
  });

  it('warns when a property with entries is unticked, and not for one without', () => {
    render();

    untick(1);
    untick(3);

    expect(text('#complianceLogbookPlacementWarning-1')).toBe(
      'Logbogen fjernes fra appen på ejendommen. De 3 registreringer bliver i Status.');
    expect(q('#complianceLogbookPlacementWarning-3')).toBeNull();
  });

  it('Læg på alle ejendomme ticks every property without a request; Gem sends them in one PUT', () => {
    render();

    q<HTMLButtonElement>('#complianceLogbookPlaceAll')!.click();
    detectChanges(fixture);
    expect([1, 2, 3].map(id => box(id).checked)).toEqual([true, true, true]);
    expect(updatePlacements).not.toHaveBeenCalled();

    q<HTMLButtonElement>('#complianceLogbookPlacementsSave')!.click();
    expect(updatePlacements).toHaveBeenCalledTimes(1);
    expect(updatePlacements).toHaveBeenCalledWith(7, [1, 2, 3]);
    expect(close).toHaveBeenCalledWith(true);
  });

  it('Gem sends only the ticked properties', () => {
    render();

    untick(1);
    q<HTMLButtonElement>('#complianceLogbookPlacementsSave')!.click();

    expect(updatePlacements).toHaveBeenCalledWith(7, [3]);
  });

  it('a refused save stays open with the reason', () => {
    render(of({success: false, message: 'Ukendt ejendom', model: []}));

    q<HTMLButtonElement>('#complianceLogbookPlacementsSave')!.click();
    detectChanges(fixture);

    expect(close).not.toHaveBeenCalled();
    expect(text('#complianceLogbookPlacementsError')).toBe('Ukendt ejendom');
  });
});
