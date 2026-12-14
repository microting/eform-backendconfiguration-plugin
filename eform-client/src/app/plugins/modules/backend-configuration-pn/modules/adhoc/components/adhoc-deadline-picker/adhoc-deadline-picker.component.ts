import {Component, EventEmitter, HostListener, Input, Output} from '@angular/core';
import {NgClass, NgFor, NgIf} from '@angular/common';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {MatIcon} from '@angular/material/icon';
import {
  AdhocDeadlineValue,
  addDays,
  formatIsoDate,
  monthGrid,
  tenantToday,
} from '../adhoc-task-panel/adhoc-task-panel.util';

type QuickPick = 'today' | 'tomorrow' | 'week';

/**
 * "Udfør senest" (O10): quick picks I dag / I morgen / 1 uge, "Sæt dato" opening a Monday-first month with ISO week
 * numbers (mat-datepicker has none), and "Fjern frist". Dates are yyyy-MM-dd in the tenant zone; past days (against
 * the tenant's today) are disabled. A date change keeps the stored time; there is no time input on the web in v1.
 */
@Component({
  selector: 'app-adhoc-deadline-picker',
  imports: [NgFor, NgIf, NgClass, TranslatePipe, MatIcon],
  templateUrl: './adhoc-deadline-picker.component.html',
})
export class AdhocDeadlinePickerComponent {
  @Input() value: AdhocDeadlineValue = {date: null, timeMinutes: null};
  @Input() timeZone?: string;
  @Input() disabled = false;
  @Output() valueChange = new EventEmitter<AdhocDeadlineValue>();

  calendarOpen = false;
  viewYear = 0;
  /** 0-11. */
  viewMonth = 0;

  constructor(private translateService: TranslateService) {}

  get today(): string {
    return tenantToday(this.timeZone);
  }

  quickDate(pick: QuickPick): string {
    const days = {today: 0, tomorrow: 1, week: 7}[pick];
    return addDays(this.today, days);
  }

  isQuick(pick: QuickPick): boolean {
    return !!this.value?.date && this.value.date === this.quickDate(pick);
  }

  /** The picked date when it is none of the quick picks ("Sæt dato" otherwise). */
  get customLabel(): string | null {
    const date = this.value?.date;
    if (!date || (['today', 'tomorrow', 'week'] as QuickPick[]).some((p) => this.isQuick(p))) {
      return null;
    }
    return formatIsoDate(date);
  }

  get weeks() {
    return monthGrid(this.viewYear, this.viewMonth);
  }

  /** `weeks` is rebuilt on every check; tracked by date, the day buttons keep their elements (and clicks and focus). */
  trackWeek(_: number, row: {days: {date: string}[]}): string {
    return row.days[0].date;
  }

  trackDay(_: number, day: {date: string}): string {
    return day.date;
  }

  private get locale(): string {
    return (this.translateService.currentLang || '').startsWith('da') ? 'da-DK' : 'en-GB';
  }

  get monthLabel(): string {
    return new Intl.DateTimeFormat(this.locale, {month: 'long', year: 'numeric', timeZone: 'UTC'})
      .format(new Date(Date.UTC(this.viewYear, this.viewMonth, 1)));
  }

  /** Mon-Sun short names (2026-12-07 is a Monday). */
  get weekdayLabels(): string[] {
    const fmt = new Intl.DateTimeFormat(this.locale, {weekday: 'short', timeZone: 'UTC'});
    return Array.from({length: 7}, (_, i) => fmt.format(new Date(Date.UTC(2026, 11, 7 + i))));
  }

  dayNumber(date: string): number {
    return parseInt(date.slice(8, 10), 10);
  }

  isPast(date: string): boolean {
    return date < this.today;
  }

  pick(pick: QuickPick): void {
    this.emitDate(this.quickDate(pick));
  }

  toggleCalendar(): void {
    if (this.disabled) {
      return;
    }
    if (this.calendarOpen) {
      this.calendarOpen = false;
      return;
    }
    const [y, m] = (this.value?.date || this.today).split('-').map((v) => parseInt(v, 10));
    this.viewYear = y;
    this.viewMonth = m - 1;
    this.calendarOpen = true;
  }

  shiftMonth(delta: number): void {
    const next = new Date(Date.UTC(this.viewYear, this.viewMonth + delta, 1));
    this.viewYear = next.getUTCFullYear();
    this.viewMonth = next.getUTCMonth();
  }

  pickDay(date: string): void {
    if (this.isPast(date)) {
      return;
    }
    this.emitDate(date);
    this.calendarOpen = false;
  }

  clear(): void {
    if (this.disabled) {
      return;
    }
    this.valueChange.emit({date: null, timeMinutes: null});
  }

  closeCalendar(): void {
    this.calendarOpen = false;
  }

  @HostListener('keydown.escape', ['$event'])
  onEscape(event: Event): void {
    if (this.calendarOpen) {
      // The panel listens for Escape too (close the panel); an open calendar takes it first.
      event.stopPropagation();
      this.calendarOpen = false;
    }
  }

  private emitDate(date: string): void {
    if (this.disabled) {
      return;
    }
    this.valueChange.emit({date, timeMinutes: this.value?.timeMinutes ?? null});
  }
}
