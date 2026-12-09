import {Component, EventEmitter, Input, OnChanges, Output} from '@angular/core';
import {NgFor} from '@angular/common';
import {TranslatePipe} from '@ngx-translate/core';
import {MAT_DATE_FORMATS, MatDateFormats} from '@angular/material/core';
import {MatFormField, MatLabel, MatSuffix} from '@angular/material/form-field';
import {MatInput} from '@angular/material/input';
import {MatDatepicker, MatDatepickerInput, MatDatepickerToggle} from '@angular/material/datepicker';
import {format, parseISO} from 'date-fns';
import {
  ADHOC_PERIOD_LABEL_KEYS,
  ADHOC_PERIOD_PRESETS,
  AdhocPeriodPreset,
  AdhocPeriodRange,
  AdhocPeriodValue,
  adhocPeriodRange,
  toIsoDay,
} from '../../adhoc-period.util';

/** The Fra/Til fields read and write dd.MM.yyyy (mockup Web 5); the host provides the date-fns adapter. */
const ADHOC_PERIOD_DATE_FORMATS: MatDateFormats = {
  parse: {dateInput: 'dd.MM.yyyy'},
  display: {dateInput: 'dd.MM.yyyy', monthYearLabel: 'MMM yyyy', dateA11yLabel: 'PP', monthYearA11yLabel: 'MMMM yyyy'},
};

/**
 * The period row of Udførte and Arkiverede (spec §18 Web 5): six chips, Fra/Til and the "Aktiv periode" line. It
 * holds no state: the container passes the stored value and the tenant's today, and stores what this emits.
 */
@Component({
  selector: 'app-adhoc-period-filter',
  imports: [NgFor, TranslatePipe, MatFormField, MatLabel, MatSuffix, MatInput, MatDatepicker, MatDatepickerInput, MatDatepickerToggle],
  templateUrl: './adhoc-period-filter.component.html',
  providers: [{provide: MAT_DATE_FORMATS, useValue: ADHOC_PERIOD_DATE_FORMATS}],
})
export class AdhocPeriodFilterComponent implements OnChanges {
  @Input() value: AdhocPeriodValue;
  /** The tenant's day, `yyyy-MM-dd`. */
  @Input() today: string;
  /** On Arkiverede the period is the archive date (the server filters ArchivedAt there); the label says so. */
  @Input() archived = false;
  @Output() valueChange = new EventEmitter<AdhocPeriodValue>();

  readonly presets = ADHOC_PERIOD_PRESETS;
  readonly labelKeys = ADHOC_PERIOD_LABEL_KEYS;

  /** The resolved range, and the same as Dates (the Fra/Til fields) and as dd.MM.yyyy (the "Aktiv periode" line). */
  range: AdhocPeriodRange;
  fromDate: Date;
  toDate: Date;
  rangeText: {from: string; to: string};

  ngOnChanges(): void {
    this.range = adhocPeriodRange(this.value, this.today);
    this.fromDate = parseISO(this.range.from);
    this.toDate = parseISO(this.range.to);
    this.rangeText = {from: format(this.fromDate, 'dd.MM.yyyy'), to: format(this.toDate, 'dd.MM.yyyy')};
  }

  get labelKey(): string {
    return this.archived ? 'Period by archive date' : 'Period';
  }

  /** The selected chip again does nothing; "Egen periode" starts from the range shown. */
  onPreset(period: AdhocPeriodPreset): void {
    if (period === this.value.period) {
      return;
    }
    let value: AdhocPeriodValue;
    if (period === 'custom') {
      value = {period, periodFrom: this.range.from, periodTo: this.range.to};
    } else {
      value = {period, periodFrom: null, periodTo: null};
    }
    this.valueChange.emit(value);
  }

  /** Editing a date switches to "Egen periode"; the other side keeps the date it shows. */
  onFrom(date: Date | null): void {
    this.valueChange.emit({period: 'custom', periodFrom: date ? toIsoDay(date) : null, periodTo: this.range.to});
  }

  onTo(date: Date | null): void {
    this.valueChange.emit({period: 'custom', periodFrom: this.range.from, periodTo: date ? toIsoDay(date) : null});
  }
}
