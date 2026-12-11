import {Component, EventEmitter, Input, OnDestroy, OnInit, Output} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatFormField, MatLabel, MatSuffix} from '@angular/material/form-field';
import {MatIcon} from '@angular/material/icon';
import {MatInput} from '@angular/material/input';
import {MtxSelectModule} from '@ng-matero/extensions/select';
import {TranslatePipe} from '@ngx-translate/core';
import {Subject} from 'rxjs';
import {debounceTime, takeUntil} from 'rxjs/operators';
import {CommonDictionaryModel} from 'src/app/common/models';
import {NotificationDispatchKind} from '../../../../models';
import {
  DEFAULT_PERIOD_DAYS,
  OVERVIEW_KIND_OPTIONS,
  PERIOD_OPTIONS,
  STATE_FILTER_OPTIONS,
} from '../../notifications.helpers';

/** What the filters hold; the page turns it into a request (UTC range, states). */
export interface NotificationsFilterValue {
  periodDays: number;
  sdkSiteIds: number[];
  stateKeys: string[];
  propertyIds: number[];
  /** Row types (OVERVIEW_KINDS); empty means all. */
  kinds: NotificationDispatchKind[];
  searchText: string;
}

export function defaultFilterValue(): NotificationsFilterValue {
  return {periodDays: DEFAULT_PERIOD_DAYS, sdkSiteIds: [], stateKeys: [], propertyIds: [], kinds: [], searchText: ''};
}

/**
 * Period, worker, status, property, type (task reminders and the other visible pushes) and a title search. The search
 * is debounced; every other change emits at once.
 */
@Component({
  selector: 'app-notifications-filters',
  imports: [FormsModule, TranslatePipe, MatFormField, MatLabel, MatSuffix, MatIcon, MatInput, MtxSelectModule],
  templateUrl: './notifications-filters.component.html',
  styleUrls: ['./notifications-filters.component.scss'],
})
export class NotificationsFiltersComponent implements OnInit, OnDestroy {
  @Input() workers: CommonDictionaryModel[] = [];
  @Input() properties: CommonDictionaryModel[] = [];
  @Output() filtersChanged = new EventEmitter<NotificationsFilterValue>();

  readonly periods = PERIOD_OPTIONS;
  readonly stateOptions = STATE_FILTER_OPTIONS;
  readonly kindOptions = OVERVIEW_KIND_OPTIONS;
  filters: NotificationsFilterValue = defaultFilterValue();

  private searchChanged = new Subject<void>();
  private destroy$ = new Subject<void>();

  ngOnInit(): void {
    this.searchChanged.pipe(debounceTime(300), takeUntil(this.destroy$)).subscribe(() => this.emit());
  }

  ngOnDestroy(): void {
    this.destroy$.next();
    this.destroy$.complete();
  }

  emit(): void {
    this.filtersChanged.emit({...this.filters});
  }

  onSearchChange(value: string): void {
    this.filters.searchText = value;
    this.searchChanged.next();
  }
}
