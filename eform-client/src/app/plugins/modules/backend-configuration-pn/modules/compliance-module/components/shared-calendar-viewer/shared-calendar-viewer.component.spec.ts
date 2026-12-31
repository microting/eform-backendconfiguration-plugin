import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {EMPTY, of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {SharedCalendarModel, SharedCalendarRange} from '../../../../public/shared-calendar/shared-calendar.models';
import {ComplianceSharedCalendarsService} from '../../services/compliance-shared-calendars.service';
import {ComplianceSharedCalendarLinkBarComponent} from '../shared-calendar-link-bar/shared-calendar-link-bar.component';
import {ComplianceSharedCalendarViewerComponent} from './shared-calendar-viewer.component';

function answer(range: SharedCalendarRange): SharedCalendarModel {
  return {
    property: 'Ejendom A',
    sets: [{key: 1, name: 'Miljøtilsyn'}],
    generatedAt: new Date('2026-12-19T08:14:00Z'),
    from: range.from,
    to: range.to,
    entries: [{
      date: '2026-12-03', set: 1, group: 'Kontrolplan', control: 'Vandsystem', place: 'Stald 2', state: 'done',
      doneOn: '2026-12-03',
    }],
  };
}

describe('ComplianceSharedCalendarViewerComponent', () => {
  let fixture: ComponentFixture<ComplianceSharedCalendarViewerComponent>;
  let service: {
    getSharedCalendar: ReturnType<typeof vi.fn>; getSharedCalendars: ReturnType<typeof vi.fn>;
    saveSets: ReturnType<typeof vi.fn>;
  };
  let propertyId: string;
  let dialog: {open: ReturnType<typeof vi.fn>};

  const el = (): HTMLElement => fixture.nativeElement;

  beforeEach(() => {
    propertyId = '11';
    vi.useFakeTimers({toFake: ['Date']});
    vi.setSystemTime(new Date(2026, 11, 19, 10, 0));
    dialog = {open: vi.fn()};
    service = {
      getSharedCalendar: vi.fn((_id: number, range: SharedCalendarRange) =>
        of({success: true, message: '', model: answer(range)})),
      // The share overlay (its own spec) loads the property's link from the tab's rows.
      getSharedCalendars: vi.fn(() => of({success: true, message: '', model: []})),
      saveSets: vi.fn(() => of({success: true, message: '', model: [1]})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceSharedCalendarViewerComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceSharedCalendarsService, useValue: service},
        {provide: ActivatedRoute, useValue: {get paramMap() {
          return of(convertToParamMap({propertyId}));
        }}},
        {provide: Router, useValue: {navigate: vi.fn()}},
        {provide: MatDialog, useValue: dialog},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    vi.useRealTimers();
  });

  it('loads the range the view asks for through the admin endpoint', () => {
    fixture = TestBed.createComponent(ComplianceSharedCalendarViewerComponent);
    detectChanges(fixture);
    detectChanges(fixture);

    expect(service.getSharedCalendar.mock.calls).toEqual([[11, {from: '2026-11-30', to: '2027-01-10'}]]);
    expect(el().querySelector('#sharedCalendarProperty')!.textContent!.trim()).toBe('Ejendom A');
    const cell = el().querySelector('.shared-calendar-day[data-date="2026-12-03"]')!;
    expect(cell.querySelector('.shared-calendar-entry')!.textContent).toContain('Vandsystem');

    (el().querySelector('#sharedCalendarNextBtn') as HTMLButtonElement).click();
    detectChanges(fixture);

    expect(service.getSharedCalendar.mock.calls.at(-1)).toEqual([11, {from: '2026-12-28', to: '2027-02-07'}]);
  });

  it('shows the load error for a property id that is not a number, and loads nothing', () => {
    propertyId = 'abc';
    fixture = TestBed.createComponent(ComplianceSharedCalendarViewerComponent);
    detectChanges(fixture);
    detectChanges(fixture);

    expect(service.getSharedCalendar).not.toHaveBeenCalled();
    expect(el().querySelector('#complianceSharedCalendarError')!.textContent!.trim()).toBe(
      'Kalenderen kunne ikke hentes');
  });

  it('opens "Opsæt kalender" and, after a save, loads the range on screen again', () => {
    service.getSharedCalendars.mockReturnValue(of({success: true, message: '', model: [{
      propertyId: 11, propertyName: 'Ejendom A', chr: null, link: null, shownSetIds: [1],
      sets: [{controlSetId: 1, name: 'Miljøtilsyn', isLocked: true, controlCount: 4, runningCount: 4}],
    }]}));
    fixture = TestBed.createComponent(ComplianceSharedCalendarViewerComponent);
    detectChanges(fixture);
    detectChanges(fixture);
    expect(el().querySelector('#complianceSharedCalendarSets-11')).toBeNull();

    (el().querySelector('#complianceSharedCalendarSetUpBtn') as HTMLButtonElement).click();
    detectChanges(fixture);
    const loadsBefore = service.getSharedCalendar.mock.calls.length;
    (el().querySelector('#complianceSharedCalendarSetsSaveBtn') as HTMLButtonElement).click();
    detectChanges(fixture);

    // The property's only set is ticked: all sets, saved as no choice.
    expect(service.saveSets).toHaveBeenCalledWith(11, []);
    expect(service.getSharedCalendar.mock.calls.length).toBe(loadsBefore + 1);
    expect(service.getSharedCalendar.mock.calls.at(-1)).toEqual([11, {from: '2026-11-30', to: '2027-01-10'}]);
  });

  it('opens the share overlay from "Del med link" and keeps the calendar where it is', () => {
    service.getSharedCalendars.mockReturnValue(of({success: true, message: '', model: [{
      propertyId: 11, propertyName: 'Ejendom A', chr: null, link: null, shownSetIds: [1], sets: [],
    }]}));
    fixture = TestBed.createComponent(ComplianceSharedCalendarViewerComponent);
    detectChanges(fixture);
    detectChanges(fixture);
    expect(el().querySelector('#complianceSharedCalendarOpenShareLabel')!.textContent!.trim()).toBe('Del med link');
    expect(el().querySelector('#complianceSharedCalendarOpenShareBtn mat-icon')!.getAttribute('aria-hidden')).toBe('true');
    expect(el().querySelector('#complianceSharedCalendarLinkPanel')).toBeNull();

    (el().querySelector('#complianceSharedCalendarOpenShareBtn') as HTMLButtonElement).click();

    expect(dialog.open).toHaveBeenCalledTimes(1);
    expect(dialog.open.mock.calls[0][0]).toBe(ComplianceSharedCalendarLinkBarComponent);
    expect(dialog.open.mock.calls[0][1].data).toEqual({propertyId: 11, propertyName: 'Ejendom A'});
  });

  it('shows the generic error when the property row load completes with no value', () => {
    service.getSharedCalendars.mockReturnValue(EMPTY);
    fixture = TestBed.createComponent(ComplianceSharedCalendarViewerComponent);
    detectChanges(fixture);
    detectChanges(fixture);

    expect(el().querySelector('#complianceSharedCalendarSetsLoadError')!.textContent!.trim()).toBe(
      'Kalenderne kunne ikke hentes');
    expect(el().querySelector('#complianceSharedCalendarSetUpBtn')).toBeNull();
  });
});
