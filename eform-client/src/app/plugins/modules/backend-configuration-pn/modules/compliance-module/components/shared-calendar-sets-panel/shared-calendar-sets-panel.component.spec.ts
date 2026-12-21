import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {EMPTY, of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {SharedCalendarRowModel} from '../../../../public/shared-calendar/shared-calendar.models';
import {ComplianceSharedCalendarsService} from '../../services/compliance-shared-calendars.service';
import {ComplianceSharedCalendarSetsPanelComponent} from './shared-calendar-sets-panel.component';

function row(shown: number[]): SharedCalendarRowModel {
  return {
    propertyId: 11,
    propertyName: 'Ejendom A',
    chr: null,
    sets: [
      {controlSetId: 1, name: 'Miljøtilsyn', isLocked: true, controlCount: 4, runningCount: 4},
      {controlSetId: 2, name: 'Egenkontrol', isLocked: false, controlCount: 2, runningCount: 1},
    ],
    shownSetIds: shown,
    link: null,
  };
}

describe('ComplianceSharedCalendarSetsPanelComponent', () => {
  let fixture: ComponentFixture<ComplianceSharedCalendarSetsPanelComponent>;
  let service: {saveSets: ReturnType<typeof vi.fn>};
  let saved: number[][];

  const el = (): HTMLElement => fixture.nativeElement;
  const box = (id: number) => el().querySelector(`#complianceSharedCalendarSet-${id}`) as HTMLInputElement;
  const saveBtn = () => el().querySelector('#complianceSharedCalendarSetsSaveBtn') as HTMLButtonElement;
  const text = (selector: string) => el().querySelector(selector)?.textContent?.trim();

  function create(shown: number[]): void {
    fixture = TestBed.createComponent(ComplianceSharedCalendarSetsPanelComponent);
    fixture.componentRef.setInput('row', row(shown));
    fixture.componentInstance.saved.subscribe((ids: number[]) => saved.push(ids));
    detectChanges(fixture);
  }

  function toggle(id: number, on: boolean): void {
    box(id).checked = on;
    box(id).dispatchEvent(new Event('change'));
    detectChanges(fixture);
  }

  beforeEach(() => {
    saved = [];
    service = {saveSets: vi.fn(() => of({success: true, message: '', model: [1]}))};
    TestBed.configureTestingModule({
      imports: [ComplianceSharedCalendarSetsPanelComponent, TranslateModule.forRoot()],
      providers: [{provide: ComplianceSharedCalendarsService, useValue: service}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  it('prechecks the shown sets, disables Gem with none checked, saves and says "Kalenderen for Ejendom A viser nu: Miljøtilsyn."', () => {
    create([1]);

    expect(box(1).checked).toBe(true);
    expect(box(2).checked).toBe(false);
    expect(text('#complianceSharedCalendarSetRunning-1')).toBe('4 kontroller kører');
    expect(text('#complianceSharedCalendarSetRunning-2')).toBe('1 kontroller kører');
    expect(saveBtn().disabled).toBe(false);

    toggle(1, false);
    expect(saveBtn().disabled).toBe(true);
    expect(el().querySelector('#complianceSharedCalendarSetsNone')).not.toBeNull();

    toggle(1, true);
    saveBtn().click();
    detectChanges(fixture);

    expect(service.saveSets).toHaveBeenCalledWith(11, [1]);
    expect(text('#complianceSharedCalendarSetsResult')).toBe('Kalenderen for Ejendom A viser nu: Miljøtilsyn.');
    expect(saved).toEqual([[1]]);
  });

  it('sends the checked sets in the row order', () => {
    service.saveSets.mockReturnValue(of({success: true, message: '', model: [1]}));
    create([2]);
    toggle(1, true);
    toggle(2, false);
    saveBtn().click();
    detectChanges(fixture);

    expect(service.saveSets).toHaveBeenCalledWith(11, [1]);
  });

  it('saves no choice when every set is ticked, and lists what the server answers', () => {
    service.saveSets.mockReturnValue(of({success: true, message: '', model: [1, 2]}));
    create([2]);
    toggle(1, true);
    saveBtn().click();
    detectChanges(fixture);

    expect(service.saveSets).toHaveBeenCalledWith(11, []);
    expect(text('#complianceSharedCalendarSetsResult')).toBe('Kalenderen for Ejendom A viser nu: Miljøtilsyn, Egenkontrol.');
  });

  it('shows the server reason and keeps Gem usable when the save is refused', () => {
    service.saveSets.mockReturnValue(throwError(() => ({error: {message: 'Sættet er ikke på ejendommen'}})));
    create([1]);
    saveBtn().click();
    detectChanges(fixture);

    expect(text('#complianceSharedCalendarSetsError')).toBe('Sættet er ikke på ejendommen');
    expect(saveBtn().disabled).toBe(false);
    expect(saved).toEqual([]);
  });

  it('shows the generic error and frees Gem when the call completes with no value', () => {
    service.saveSets.mockReturnValue(EMPTY);
    create([1]);
    saveBtn().click();
    detectChanges(fixture);

    expect(text('#complianceSharedCalendarSetsError')).toBe(da['Compliance module: The calendar sets could not be saved']);
    expect(saveBtn().disabled).toBe(false);
    expect(el().querySelector('#complianceSharedCalendarSetsResult')).toBeNull();
    expect(saved).toEqual([]);
  });
});
