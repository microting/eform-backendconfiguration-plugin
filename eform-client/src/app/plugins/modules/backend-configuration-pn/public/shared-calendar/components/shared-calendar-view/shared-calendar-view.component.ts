import {Component, EventEmitter, Input, OnChanges, OnInit, Output, SimpleChanges, inject} from '@angular/core';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {addDays, addMonths, format, isSameDay, isSameMonth, max, min, startOfDay, startOfMonth, startOfWeek} from 'date-fns';
import {
  SharedCalendarEntryModel,
  SharedCalendarEntryState,
  SharedCalendarModel,
  SharedCalendarRange,
  SharedCalendarSetModel,
} from '../../shared-calendar.models';

/** How many entries a month cell shows before "+ n mere". */
const MONTH_CELL_ENTRIES = 3;

const MONDAY = {weekStartsOn: 1} as const;

/** The weekday heads, Monday first (existing keys). */
const WEEKDAYS = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];

export const SHARED_CALENDAR_STATE_SYMBOLS: Record<SharedCalendarEntryState, string> = {
  done: '✓',
  missed: '!',
  upcoming: '○',
};

export const SHARED_CALENDAR_STATE_LABELS: Record<SharedCalendarEntryState, string> = {
  done: 'Finished',
  missed: 'Compliance module: Not done by the deadline',
  upcoming: 'Compliance module: Upcoming',
};

/** The class colouring a set's entries and swatch (eform-client/src/scss/components/_workspace-patterns.scss). */
export function setColorClass(key: number): string {
  return `set-color-${(((key - 1) % 6) + 6) % 6 + 1}`;
}

interface CalendarCell {
  key: string;
  date: Date;
  outside: boolean;
  today: boolean;
  entries: SharedCalendarEntryModel[];
}

function dateKey(date: Date): string {
  return format(date, 'yyyy-MM-dd');
}

/** The browse window and the months and weeks navigation may reach (SharedCalendarRange.Window). */
interface CalendarBounds {
  /** The key of the day the bounds were computed from. */
  day: string;
  /** The Monday of the week holding 1 January last year. */
  start: Date;
  /** The Sunday of the week holding today + 12 months. */
  end: Date;
  /** January last year: its grid starts on `start`. */
  firstMonth: Date;
  /** The month of today + 12 months: its six weeks cover the week holding `end`. */
  lastMonth: Date;
  /** The Monday of the week holding `end`. */
  lastWeek: Date;
}

function boundsFor(day: Date): CalendarBounds {
  const firstMonth = new Date(day.getFullYear() - 1, 0, 1);
  const last = addMonths(day, 12);
  const lastWeek = startOfWeek(last, MONDAY);
  return {
    day: dateKey(day),
    start: startOfWeek(firstMonth, MONDAY),
    end: addDays(lastWeek, 6),
    firstMonth,
    lastMonth: startOfMonth(last),
    lastWeek,
  };
}

/** The server's date (Copenhagen, as SharedCalendarService.Today) when it made the answer. */
function serverDay(generatedAt: string | Date): Date | null {
  const at = new Date(generatedAt);
  if (isNaN(at.getTime())) {
    return null;
  }
  const key = new Intl.DateTimeFormat('en-CA', {timeZone: 'Europe/Copenhagen'}).format(at);
  return /^\d{4}-\d{2}-\d{2}$/.test(key) ? parseDateKey(key) : null;
}

const NAV_LABELS = {
  month: {prev: 'Previous month', next: 'Next month'},
  week: {prev: 'Previous week', next: 'Next week'},
} as const;

/** A "yyyy-MM-dd" text as a local date (never new Date(text): that is UTC midnight). */
function parseDateKey(value: string): Date {
  const [y, m, d] = value.split('-').map(Number);
  return new Date(y, m - 1, d);
}

/**
 * A property's show-only calendar: a Monday-to-Sunday month grid over six weeks, or a week of seven columns. Used by
 * the admin viewer and the public page; it fetches nothing itself but emits the range it shows (on init and on every
 * navigation), and its parent feeds it the answer. Navigation stops at the browse window, the same rule as the
 * server's SharedCalendarRange.Window: from the Monday of the week holding 1 January last year to the Sunday of the
 * week holding today + 12 months. Once an answer arrives, the window follows the server's date (its generatedAt), so
 * a client clock off by a day never asks for a range the server refuses. The set chips filter the entries in the
 * client.
 */
@Component({
  selector: 'app-shared-calendar-view',
  imports: [TranslatePipe],
  templateUrl: './shared-calendar-view.component.html',
})
export class SharedCalendarViewComponent implements OnInit, OnChanges {
  private translate = inject(TranslateService);

  @Input() calendar: SharedCalendarModel | null = null;
  @Input() today: Date = new Date();
  /** Dims the grid while the parent loads a range. */
  @Input() loading = false;
  @Output() rangeChange = new EventEmitter<SharedCalendarRange>();

  readonly weekdays = WEEKDAYS;
  readonly symbols = SHARED_CALENDAR_STATE_SYMBOLS;
  readonly stateLabels = SHARED_CALENDAR_STATE_LABELS;
  readonly navLabels = NAV_LABELS;
  readonly setColorClass = setColorClass;
  readonly monthCellEntries = MONTH_CELL_ENTRIES;

  mode: 'month' | 'week' = 'month';
  /** The 1st of the shown month, or the Monday of the shown week. */
  anchor = startOfMonth(new Date());
  cells: CalendarCell[] = [];
  /** The set keys the chips have switched off. */
  hidden = new Set<number>();

  /** Today as given: the marked day and "I dag". */
  private day = startOfDay(new Date());
  private bounds = boundsFor(this.day);
  private emitted: SharedCalendarRange | null = null;
  private initialised = false;

  ngOnInit(): void {
    this.day = startOfDay(this.today);
    this.bounds = boundsFor(this.day);
    this.anchor = startOfMonth(this.day);
    this.initialised = true;
    this.go(true);
  }

  ngOnChanges(changes: SimpleChanges): void {
    if (!this.initialised) {
      return;
    }
    if (changes['today']) {
      this.day = startOfDay(this.today);
      this.bounds = boundsFor(this.day);
    }
    const server = this.calendar ? serverDay(this.calendar.generatedAt) : null;
    if (server && dateKey(server) !== this.bounds.day) {
      this.bounds = boundsFor(server);
    }
    // The bounds may have moved: keep the anchor inside and ask again only when the range changed.
    this.anchor = this.clampAnchor(this.anchor);
    this.go(false);
  }

  // ------------------------------------------------------------------ navigation

  get canPrev(): boolean {
    return this.anchor > (this.mode === 'month' ? this.bounds.firstMonth : this.bounds.start);
  }

  get canNext(): boolean {
    return this.anchor < (this.mode === 'month' ? this.bounds.lastMonth : this.bounds.lastWeek);
  }

  /** [<] (-1) and [>] (1): a month or a week. */
  step(direction: -1 | 1): void {
    if (direction < 0 ? this.canPrev : this.canNext) {
      this.anchor = this.mode === 'month' ? addMonths(this.anchor, direction) : addDays(this.anchor, 7 * direction);
      this.go(true);
    }
  }

  goToday(): void {
    this.anchor = this.clampAnchor(this.mode === 'month' ? startOfMonth(this.day) : startOfWeek(this.day, MONDAY));
    this.go(true);
  }

  setMode(mode: 'month' | 'week'): void {
    if (mode === this.mode) {
      return;
    }
    if (mode === 'week') {
      // The week of today when it is in the shown month, else the week of the month's 1st.
      this.openWeek(isSameMonth(this.day, this.anchor) ? this.day : this.anchor);
    } else {
      this.mode = 'month';
      this.anchor = this.clampAnchor(startOfMonth(this.anchor));
      this.go(true);
    }
  }

  /** "+ n mere": the week holding the day. */
  openWeek(date: Date): void {
    this.mode = 'week';
    this.anchor = this.clampAnchor(startOfWeek(date, MONDAY));
    this.go(true);
  }

  // ------------------------------------------------------------------ sets

  get showChips(): boolean {
    return (this.calendar?.sets.length ?? 0) > 1;
  }

  toggleSet(set: SharedCalendarSetModel): void {
    if (!this.hidden.delete(set.key)) {
      this.hidden.add(set.key);
    }
    this.rebuild();
  }

  setName(key: number): string {
    return this.calendar?.sets.find(s => s.key === key)?.name ?? '';
  }

  // ------------------------------------------------------------------ text

  /** "December 2026" in the current language. */
  title(): string {
    const text = this.formatDate(this.anchor, {month: 'long', year: 'numeric'});
    return text.charAt(0).toUpperCase() + text.slice(1);
  }

  /** The week's "30. nov. – 6. dec. 2026". */
  weekTitle(): string {
    return `${this.formatDate(this.anchor, {day: 'numeric', month: 'short'})} – ${
      this.formatDate(addDays(this.anchor, 6), {day: 'numeric', month: 'short', year: 'numeric'})}`;
  }

  /** "3. dec." */
  shortDate(value: string): string {
    return this.formatDate(parseDateKey(value), {day: 'numeric', month: 'short'});
  }

  updatedOn(): string {
    const value = this.calendar?.generatedAt;
    return value ? this.formatDate(new Date(value), {day: 'numeric', month: 'short', year: 'numeric'}) : '';
  }

  /** The names of the sets the calendar shows, joined. */
  setNames(): string {
    return (this.calendar?.sets ?? []).map(s => s.name).join(', ');
  }

  controlText(entry: SharedCalendarEntryModel): string {
    return entry.place ? `${entry.control} – ${entry.place}` : entry.control;
  }

  // ------------------------------------------------------------------ grid

  private clampAnchor(anchor: Date): Date {
    const [low, high] = this.mode === 'month'
      ? [this.bounds.firstMonth, this.bounds.lastMonth]
      : [this.bounds.start, this.bounds.lastWeek];
    return min([max([anchor, low]), high]);
  }

  /** The month grid (the Monday on or before the 1st, six weeks) or the week, clamped to the window. */
  private shownDays(): Date[] {
    const first = this.mode === 'month' ? startOfWeek(this.anchor, MONDAY) : this.anchor;
    const {start, end} = this.bounds;
    return Array.from({length: this.mode === 'month' ? 42 : 7}, (_, i) => addDays(first, i))
      .filter(d => d >= start && d <= end);
  }

  /** Rebuilds the cells and emits the range: always on navigation, else only when it changed. */
  private go(navigation: boolean): void {
    this.rebuild();
    if (!this.cells.length) {
      return;
    }
    const range = {from: this.cells[0].key, to: this.cells[this.cells.length - 1].key};
    if (navigation || range.from !== this.emitted?.from || range.to !== this.emitted?.to) {
      this.emitted = range;
      this.rangeChange.emit({...range});
    }
  }

  private rebuild(): void {
    const byDate = new Map<string, SharedCalendarEntryModel[]>();
    for (const entry of this.calendar?.entries ?? []) {
      if (!this.hidden.has(entry.set)) {
        byDate.set(entry.date, [...(byDate.get(entry.date) ?? []), entry]);
      }
    }
    this.cells = this.shownDays().map(date => {
      const key = dateKey(date);
      return {
        key,
        date,
        outside: this.mode === 'month' && !isSameMonth(date, this.anchor),
        today: isSameDay(date, this.day),
        entries: byDate.get(key) ?? [],
      };
    });
  }

  private formatDate(date: Date, options: Intl.DateTimeFormatOptions): string {
    try {
      return new Intl.DateTimeFormat(this.translate.getCurrentLang() || 'da', options).format(date);
    } catch {
      return new Intl.DateTimeFormat('da', options).format(date);
    }
  }
}
