import {DatePipe} from '@angular/common';
import {Component, OnDestroy, OnInit, ViewChild, inject} from '@angular/core';
import {MatIconButton} from '@angular/material/button';
import {MatCard, MatCardContent} from '@angular/material/card';
import {MatIcon} from '@angular/material/icon';
import {PageEvent} from '@angular/material/paginator';
import {Sort} from '@angular/material/sort';
import {MatTab, MatTabContent, MatTabGroup} from '@angular/material/tabs';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {Subject, Subscription} from 'rxjs';
import {take} from 'rxjs/operators';
import {CommonDictionaryModel} from 'src/app/common/models';
import {TitleService} from 'src/app/common/services';
import {
  NotificationLogDevicesModel,
  NotificationLogRequestModel,
  NotificationLogRowModel,
  NotificationLogStatusModel,
  NotificationLogSummaryModel,
} from '../../../../models';
import {BackendConfigurationPnNotificationLogService} from '../../../../services';
import {DEFAULT_PAGE_SIZE, browserTimeZone, periodStartUtc, statesOf} from '../../notifications.helpers';
import {bindLoad} from '../../notifications-load';
import {
  NotificationsFiltersComponent,
  NotificationsFilterValue,
  defaultFilterValue,
} from '../notifications-filters/notifications-filters.component';
import {NotificationsSendLogComponent} from '../notifications-send-log/notifications-send-log.component';
import {NotificationsSummaryComponent} from '../notifications-summary/notifications-summary.component';
import {NotificationsTableComponent} from '../notifications-table/notifications-table.component';
import {NotificationsWorkersComponent} from '../notifications-workers/notifications-workers.component';

/** The host's default browser title (TitleService's initial value); AppComponent shows it alone. */
const DEFAULT_BROWSER_TITLE = 'eForm Backend';

/**
 * "Notifikationer" (admin only). Phase 1: task reminders from the outbox, with the other visible pushes from the send
 * log next to them. Tab A lists every such notification with KPI tiles,
 * a day chart, filters and a table; tab B shows each worker's devices and a 14-day strip. Phase 2: tab C, the send log
 * of every push (NotificationsSendLogComponent, which loads itself). The red banner appears when
 * the Firebase key is missing: the admin is told to contact support (there is no upload here).
 *
 * Every read is its own stream behind a trigger, wired once in ngOnInit: switchMap drops the answer of a request a
 * newer one replaced (a stale summary can never overwrite a newer filter's), and nothing accumulates subscriptions.
 * Errors: a refused read is toasted by ApiBaseService with the server's message, an HTTP error by the host's
 * interceptor (which also reports it to Sentry); both are also written to the console here.
 */
@Component({
  selector: 'app-notifications-page',
  imports: [
    DatePipe, MatCard, MatCardContent, MatIcon, MatIconButton, MatTabGroup, MatTab, MatTabContent, MatTooltip,
    TranslatePipe, NotificationsFiltersComponent, NotificationsSendLogComponent, NotificationsSummaryComponent,
    NotificationsTableComponent, NotificationsWorkersComponent,
  ],
  templateUrl: './notifications-page.component.html',
  styleUrls: ['./notifications-page.component.scss'],
})
export class NotificationsPageComponent implements OnInit, OnDestroy {
  private service = inject(BackendConfigurationPnNotificationLogService);
  private titleService = inject(TitleService);
  private translate = inject(TranslateService);

  status: NotificationLogStatusModel | null = null;
  summary: NotificationLogSummaryModel | null = null;
  rows: NotificationLogRowModel[] = [];
  total = 0;
  loading = false;
  workers: CommonDictionaryModel[] = [];
  properties: CommonDictionaryModel[] = [];
  devices: NotificationLogDevicesModel | null = null;
  devicesLoading = false;
  selectedTab = 0;

  /** The send-log tab, once it has been opened (it loads itself). */
  @ViewChild(NotificationsSendLogComponent) private sendLog?: NotificationsSendLogComponent;

  filters: NotificationsFilterValue = defaultFilterValue();
  pageIndex = 0;
  pageSize = DEFAULT_PAGE_SIZE;
  sortActive = 'sendAtUtc';
  sortDirection: 'asc' | 'desc' = 'desc';

  private rows$ = new Subject<void>();
  private summary$ = new Subject<void>();
  private status$ = new Subject<void>();
  private options$ = new Subject<void>();
  private devices$ = new Subject<void>();
  private subs = new Subscription();

  ngOnInit(): void {
    // The browser tab's title, like the host's login page; reset on leaving so the next page doesn't inherit it.
    this.subs.add(
      this.translate.get('Notifications').pipe(take(1)).subscribe((title) => this.titleService.setTitle(title)));
    bindLoad(this.subs, 'index', this.rows$, () => this.service.index(this.request()), (m) => {
      this.rows = m.rows;
      this.total = m.total;
    }, (busy) => (this.loading = busy));
    bindLoad(this.subs, 'summary', this.summary$, () => this.service.summary(this.request()), (m) => (this.summary = m));
    bindLoad(this.subs, 'status', this.status$, () => this.service.status(), (m) => (this.status = m));
    bindLoad(this.subs, 'filter options', this.options$, () => this.service.filterOptions(), (m) => {
      this.workers = m.workers;
      this.properties = m.properties;
    });
    bindLoad(this.subs, 'devices', this.devices$, () => this.service.devices(browserTimeZone()), (m) => (this.devices = m),
      (busy) => (this.devicesLoading = busy));
    this.refresh();
  }

  ngOnDestroy(): void {
    this.subs.unsubscribe();
    this.titleService.setTitle(DEFAULT_BROWSER_TITLE);
  }

  refresh(): void {
    this.status$.next();
    this.options$.next();
    this.rows$.next();
    this.summary$.next();
    if (this.selectedTab === 1 || this.devices) {
      this.devices$.next();
    }
    this.sendLog?.refresh();
  }

  onFiltersChanged(value: NotificationsFilterValue): void {
    this.filters = value;
    this.pageIndex = 0;
    this.rows$.next();
    this.summary$.next();
  }

  onPage(event: PageEvent): void {
    this.pageIndex = event.pageIndex;
    this.pageSize = event.pageSize;
    this.rows$.next();
  }

  onSort(event: Sort): void {
    this.sortActive = event.active || 'sendAtUtc';
    this.sortDirection = event.direction === 'asc' ? 'asc' : 'desc';
    this.pageIndex = 0;
    this.rows$.next();
  }

  onTabChange(index: number): void {
    this.selectedTab = index;
    if (index === 1 && !this.devices) {
      this.devices$.next();
    }
  }

  /** The filters as a request: a range of whole local days, and the browser's zone for the server's day buckets. */
  request(): NotificationLogRequestModel {
    return {
      fromUtc: periodStartUtc(this.filters.periodDays, new Date()),
      toUtc: null,
      sdkSiteIds: this.filters.sdkSiteIds,
      states: statesOf(this.filters.stateKeys),
      propertyIds: this.filters.propertyIds,
      kinds: this.filters.kinds,
      searchText: this.filters.searchText?.trim() || null,
      sort: this.sortActive,
      isSortDsc: this.sortDirection === 'desc',
      offset: this.pageIndex * this.pageSize,
      pageSize: this.pageSize,
      timeZone: browserTimeZone(),
    };
  }
}
