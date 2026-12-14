import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {NO_ERRORS_SCHEMA} from '@angular/core';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule} from '@ngx-translate/core';
import {detectChanges} from '../../../../testing/detect-changes';
import {AdhocDeadlineValue} from '../adhoc-task-panel/adhoc-task-panel.util';
import {AdhocDeadlinePickerComponent} from './adhoc-deadline-picker.component';

describe('AdhocDeadlinePickerComponent', () => {
  let fixture: ComponentFixture<AdhocDeadlinePickerComponent>;
  let component: AdhocDeadlinePickerComponent;
  let emitted: AdhocDeadlineValue[];

  function render(value: AdhocDeadlineValue = {date: null, timeMinutes: null}, disabled = false): void {
    fixture = TestBed.createComponent(AdhocDeadlinePickerComponent);
    component = fixture.componentInstance;
    fixture.componentRef.setInput('value', value);
    fixture.componentRef.setInput('timeZone', 'Europe/Copenhagen');
    fixture.componentRef.setInput('disabled', disabled);
    emitted = [];
    component.valueChange.subscribe((v) => emitted.push(v));
    detectChanges(fixture);
  }

  const q = (sel: string): HTMLButtonElement | null => fixture.nativeElement.querySelector(sel);
  const click = (sel: string) => {
    q(sel).click();
    detectChanges(fixture);
  };

  beforeEach(() => {
    // Late evening in UTC: already 10 December in Copenhagen.
    vi.useFakeTimers({toFake: ['Date']});
    vi.setSystemTime(new Date('2026-12-09T23:30:00Z'));
    TestBed.configureTestingModule({imports: [TranslateModule.forRoot()], schemas: [NO_ERRORS_SCHEMA]});
  });

  afterEach(() => {
    fixture?.destroy();
    vi.useRealTimers();
  });

  it('todayChip_emitsTenantDate', () => {
    render();
    click('#adhocDeadlineToday');
    expect(emitted).toEqual([{date: '2026-12-10', timeMinutes: null}]);
  });

  it('weekChip_isTodayPlus7', () => {
    render();
    click('#adhocDeadlineWeek');
    click('#adhocDeadlineTomorrow');
    expect(emitted.map((v) => v.date)).toEqual(['2026-12-17', '2026-12-11']);
  });

  it('quickChip_markedSelected', () => {
    render({date: '2026-12-11', timeMinutes: null});
    expect(q('#adhocDeadlineTomorrow').classList).toContain('chip-selected');
    expect(q('#adhocDeadlineTomorrow').getAttribute('aria-pressed')).toBe('true');
    expect(q('#adhocDeadlinePick').textContent).toContain('Set date');
    fixture.destroy();
    render({date: '2026-12-24', timeMinutes: null});
    expect(q('#adhocDeadlinePick').textContent).toContain('24.12.2026');
  });

  it('dateChange_keepsTime', () => {
    render({date: '2026-12-20', timeMinutes: 870});
    click('#adhocDeadlineToday');
    expect(emitted).toEqual([{date: '2026-12-10', timeMinutes: 870}]);
  });

  it('clear_emitsNulls_andHidesWhenEmpty', () => {
    render({date: '2026-12-20', timeMinutes: 870});
    click('#adhocDeadlineClear');
    expect(emitted).toEqual([{date: null, timeMinutes: null}]);
    fixture.destroy();
    render();
    expect(q('#adhocDeadlineClear')).toBeNull();
  });

  it('pick_opensCalendarAtValueMonth', () => {
    render({date: '2027-02-14', timeMinutes: null});
    click('#adhocDeadlinePick');
    expect(q('#adhocDeadlineCalendar')).not.toBeNull();
    expect(q('button[data-date="2027-02-14"]').classList).toContain('adhoc-cal__day--selected');
    click('button[data-date="2027-02-20"]');
    expect(emitted).toEqual([{date: '2027-02-20', timeMinutes: null}]);
    expect(q('#adhocDeadlineCalendar')).toBeNull();
  });

  it('pastDays_disabled_againstTenantToday', () => {
    render();
    click('#adhocDeadlinePick');
    expect(q('button[data-date="2026-12-09"]').disabled).toBe(true);
    expect(q('button[data-date="2026-12-10"]').disabled).toBe(false);
    expect(q('button[data-date="2026-12-10"]').getAttribute('aria-current')).toBe('date');
  });

  it('weekColumn_showsIsoWeeks', () => {
    render();
    click('#adhocDeadlinePick');
    const weeks = Array.from(fixture.nativeElement.querySelectorAll('tbody td.adhoc-cal__week')).map((td: any) => td.textContent.trim());
    expect(weeks).toEqual(['49', '50', '51', '52', '53']);
  });

  it('prevNext_changeMonth', () => {
    render();
    click('#adhocDeadlinePick');
    click('#adhocCalNext');
    expect(q('button[data-date="2027-01-15"]')).not.toBeNull();
    click('#adhocCalPrev');
    click('#adhocCalPrev');
    expect(q('button[data-date="2026-11-15"]')).not.toBeNull();
  });

  // A replaced button loses a click between mouse down and mouse up, and the keyboard focus.
  it('dayButtons_surviveChangeDetection', () => {
    render();
    click('#adhocDeadlinePick');
    const december = q('button[data-date="2026-12-31"]');
    detectChanges(fixture);
    expect(q('button[data-date="2026-12-31"]')).toBe(december);
    click('#adhocCalNext');
    const january = q('button[data-date="2027-01-15"]');
    detectChanges(fixture);
    expect(q('button[data-date="2027-01-15"]')).toBe(january);
  });

  it('sharedWeek_survivesStepIntoNewYear_andFollowsTheMonth', () => {
    render();
    click('#adhocDeadlinePick');
    const day = q('button[data-date="2027-01-03"]');
    expect(day.classList).toContain('adhoc-cal__day--outside');
    click('#adhocCalNext');
    expect(q('button[data-date="2027-01-03"]')).toBe(day);
    expect(day.classList).not.toContain('adhoc-cal__day--outside');
    expect(q('button[data-date="2026-12-31"]').classList).toContain('adhoc-cal__day--outside');
    day.click();
    expect(emitted).toEqual([{date: '2027-01-03', timeMinutes: null}]);
  });

  it('escape_closesCalendar', () => {
    render();
    click('#adhocDeadlinePick');
    const event = new KeyboardEvent('keydown', {key: 'Escape', bubbles: true});
    q('#adhocCalNext').dispatchEvent(event);
    detectChanges(fixture);
    expect(q('#adhocDeadlineCalendar')).toBeNull();
    click('#adhocDeadlinePick');
    expect(q('#adhocDeadlineCalendar')).not.toBeNull();
    click('#adhocCalClose');
    expect(q('#adhocDeadlineCalendar')).toBeNull();
  });

  it('disabled_blocksAllChips', () => {
    render({date: '2026-12-20', timeMinutes: null}, true);
    for (const id of ['#adhocDeadlineToday', '#adhocDeadlineTomorrow', '#adhocDeadlineWeek', '#adhocDeadlinePick']) {
      expect(q(id).disabled).toBe(true);
    }
    expect(q('#adhocDeadlineClear')).toBeNull();
    component.pick('today');
    component.toggleCalendar();
    expect(emitted).toEqual([]);
    expect(component.calendarOpen).toBe(false);
  });
});
