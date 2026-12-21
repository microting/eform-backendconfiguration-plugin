import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {SharedCalendarEntryModel, SharedCalendarModel, SharedCalendarRange} from '../../shared-calendar.models';
import {SharedCalendarViewComponent} from './shared-calendar-view.component';

function entry(date: string, control: string, extra: Partial<SharedCalendarEntryModel> = {}): SharedCalendarEntryModel {
  return {date, set: 1, group: 'Kontrolplan', control, place: null, state: 'upcoming', doneOn: null, ...extra};
}

function calendar(entries: SharedCalendarEntryModel[]): SharedCalendarModel {
  return {
    property: 'Ejendom A',
    sets: [{key: 1, name: 'Miljøtilsyn'}, {key: 2, name: 'Egen'}],
    generatedAt: '2026-12-19T08:14:00Z',
    from: '2026-11-30',
    to: '2027-01-10',
    entries,
  };
}

describe('SharedCalendarViewComponent', () => {
  let fixture: ComponentFixture<SharedCalendarViewComponent>;
  let ranges: SharedCalendarRange[];

  const el = (): HTMLElement => fixture.nativeElement;
  const days = (): HTMLElement[] => Array.from(el().querySelectorAll('.shared-calendar-day')) as HTMLElement[];
  const day = (date: string): HTMLElement => el().querySelector(`.shared-calendar-day[data-date="${date}"]`)!;
  const button = (id: string): HTMLButtonElement => el().querySelector(`#${id}`) as HTMLButtonElement;

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [SharedCalendarViewComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(SharedCalendarViewComponent);
    ranges = [];
    fixture.componentInstance.rangeChange.subscribe(range => ranges.push(range));
    // Saturday 19 December 2026: 1 December is a Tuesday.
    fixture.componentRef.setInput('today', new Date(2026, 11, 19));
  });

  afterEach(() => fixture?.destroy());

  it('draws six Monday-to-Sunday weeks from the first Monday on or before the 1st and emits that range', () => {
    detectChanges(fixture);

    expect(ranges).toEqual([{from: '2026-11-30', to: '2027-01-10'}]);
    const heads = Array.from(el().querySelectorAll('.shared-calendar-head')) as HTMLElement[];
    expect(heads.map(h => h.textContent!.trim())).toEqual(['Man', 'Tirs', 'Ons', 'Tors', 'Fre', 'Lør', 'Søn']);
    const cells = days();
    expect(cells).toHaveLength(42);
    expect(cells[0].dataset['date']).toBe('2026-11-30');
    expect(cells[41].dataset['date']).toBe('2027-01-10');
    expect(cells[0].classList.contains('shared-calendar-day--outside')).toBe(true);
    expect(day('2026-12-01').classList.contains('shared-calendar-day--outside')).toBe(false);
    expect(day('2027-01-01').classList.contains('shared-calendar-day--outside')).toBe(true);
    expect(el().querySelectorAll('.shared-calendar-day--today')).toHaveLength(1);
    expect(day('2026-12-19').classList.contains('shared-calendar-day--today')).toBe(true);
    expect(el().querySelector('#sharedCalendarTitle')!.textContent!.trim()).toBe('December 2026');
  });

  it('shows "+ 2 mere" on a day with five entries and opens that week on click', () => {
    fixture.componentRef.setInput('calendar', calendar([
      entry('2026-12-03', 'Vandsystem', {state: 'done', doneOn: '2026-12-03'}),
      entry('2026-12-03', 'Gyllebeholder', {place: 'Tank 2', set: 2}),
      entry('2026-12-03', 'Fodersystem', {state: 'missed'}),
      entry('2026-12-03', 'Lys'),
      entry('2026-12-03', 'Varme'),
      entry('2026-12-10', 'Alarm'),
    ]));
    detectChanges(fixture);

    const cell = day('2026-12-03');
    expect(cell.querySelectorAll('.shared-calendar-entry')).toHaveLength(3);
    expect(cell.querySelector('.shared-calendar-entry')!.classList.contains('set-color-1')).toBe(true);
    expect(cell.querySelectorAll('.shared-calendar-entry')[1].classList.contains('set-color-2')).toBe(true);
    const more = cell.querySelector('.shared-calendar-more') as HTMLButtonElement;
    expect(more.textContent!.trim()).toBe('+ 2 mere');
    expect(day('2026-12-10').querySelector('.shared-calendar-more')).toBeNull();

    more.click();
    detectChanges(fixture);

    expect(ranges.at(-1)).toEqual({from: '2026-11-30', to: '2026-12-06'});
    expect(el().querySelector('.shared-calendar-grid--week')).not.toBeNull();
    expect(days().map(d => d.dataset['date'])).toEqual([
      '2026-11-30', '2026-12-01', '2026-12-02', '2026-12-03', '2026-12-04', '2026-12-05', '2026-12-06',
    ]);
    const week = day('2026-12-03');
    expect(week.querySelectorAll('.shared-calendar-entry')).toHaveLength(5);
    expect(week.querySelector('.shared-calendar-more')).toBeNull();
    const texts = Array.from(week.querySelectorAll('.shared-calendar-entry'))
      .map(e => e.textContent!.replace(/\s+/g, ' ').trim());
    expect(texts[0]).toContain('Udført 3. dec.');
    expect(texts[0]).toContain('Miljøtilsyn');
    expect(texts[1]).toContain('Gyllebeholder – Tank 2');
    expect(texts[1]).toContain('Egen');
    expect(texts[2]).toContain('Ikke udført til fristen');
    expect(texts[3]).toContain('Kommende');
  });

  it('disables [<] and [>] at the edges of the browse window', () => {
    detectChanges(fixture);
    const prev = () => button('sharedCalendarPrevBtn');
    const next = () => button('sharedCalendarNextBtn');
    expect(prev().disabled).toBe(false);
    expect(next().disabled).toBe(false);

    // Back to January last year: its grid starts on the window's first day, the Monday of 1 January's week.
    for (let i = 0; i < 23; i++) {
      prev().click();
      detectChanges(fixture);
    }
    expect(el().querySelector('#sharedCalendarTitle')!.textContent!.trim()).toBe('Januar 2025');
    expect(ranges.at(-1)).toEqual({from: '2024-12-30', to: '2025-02-09'});
    expect(prev().disabled).toBe(true);
    expect(next().disabled).toBe(false);

    // On to the month of today + 12 months: its grid stops at the window's last day, a Sunday.
    button('sharedCalendarTodayBtn').click();
    detectChanges(fixture);
    expect(ranges.at(-1)).toEqual({from: '2026-11-30', to: '2027-01-10'});
    for (let i = 0; i < 12; i++) {
      next().click();
      detectChanges(fixture);
    }
    expect(el().querySelector('#sharedCalendarTitle')!.textContent!.trim()).toBe('December 2027');
    expect(ranges.at(-1)).toEqual({from: '2027-11-29', to: '2027-12-19'});
    expect(days().at(-1)!.dataset['date']).toBe('2027-12-19');
    expect(next().disabled).toBe(true);
    expect(prev().disabled).toBe(false);
    next().click();
    detectChanges(fixture);
    expect(ranges.at(-1)).toEqual({from: '2027-11-29', to: '2027-12-19'});
  });

  it('stops the week view at the first and last week of the window and clamps "+ n mere" into it', () => {
    detectChanges(fixture);
    const prev = () => button('sharedCalendarPrevBtn');
    const next = () => button('sharedCalendarNextBtn');

    button('sharedCalendarWeekBtn').click();
    detectChanges(fixture);
    expect(ranges.at(-1)).toEqual({from: '2026-12-14', to: '2026-12-20'});

    // The last week: the one holding today + 12 months (Sunday 19 December 2027).
    for (let i = 0; i < 52; i++) {
      next().click();
      detectChanges(fixture);
    }
    expect(ranges.at(-1)).toEqual({from: '2027-12-13', to: '2027-12-19'});
    expect(next().disabled).toBe(true);
    expect(prev().disabled).toBe(false);

    fixture.componentInstance.openWeek(new Date(2028, 0, 5));
    detectChanges(fixture);
    expect(ranges.at(-1)).toEqual({from: '2027-12-13', to: '2027-12-19'});

    // The first week: the one holding 1 January last year.
    fixture.componentInstance.openWeek(new Date(2024, 5, 1));
    detectChanges(fixture);
    expect(ranges.at(-1)).toEqual({from: '2024-12-30', to: '2025-01-05'});
    expect(prev().disabled).toBe(true);
    expect(next().disabled).toBe(false);
  });

  it('moves the window with a changed today and with the server date of the answer', () => {
    detectChanges(fixture);
    expect(ranges).toEqual([{from: '2026-11-30', to: '2027-01-10'}]);

    // The client's today is now 1 January 2028: January 2027 is the first month, so December 2026 is out of reach.
    fixture.componentRef.setInput('today', new Date(2028, 0, 1));
    detectChanges(fixture);
    expect(ranges.at(-1)).toEqual({from: '2026-12-28', to: '2027-02-07'});
    expect(button('sharedCalendarPrevBtn').disabled).toBe(true);
    expect(el().querySelector('.shared-calendar-day--today')).toBeNull();

    // The server made the answer on its 31 December 2027 (23:30 in Copenhagen): its window starts in 2026 again.
    const count = ranges.length;
    fixture.componentRef.setInput('calendar', {...calendar([]), generatedAt: '2027-12-31T22:30:00Z'});
    detectChanges(fixture);
    expect(ranges.length).toBe(count);
    expect(button('sharedCalendarPrevBtn').disabled).toBe(false);
    button('sharedCalendarPrevBtn').click();
    detectChanges(fixture);
    expect(ranges.at(-1)).toEqual({from: '2026-11-30', to: '2027-01-10'});
  });
});
