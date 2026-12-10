import {DatePipe, NgTemplateOutlet} from '@angular/common';
import {Component, OnDestroy, OnInit, ViewChild, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIconButton} from '@angular/material/button';
import {MatFormField, MatLabel} from '@angular/material/form-field';
import {MatIcon} from '@angular/material/icon';
import {PageEvent} from '@angular/material/paginator';
import {MatSlideToggle} from '@angular/material/slide-toggle';
import {Sort} from '@angular/material/sort';
import {MtxGrid, MtxGridColumn} from '@ng-matero/extensions/grid';
import {MtxSelectModule} from '@ng-matero/extensions/select';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {Subject, Subscription} from 'rxjs';
import {CommonDictionaryModel} from 'src/app/common/models';
import {
  NotificationDispatchKind,
  NotificationDispatchOutcome,
  NotificationSendLogDetailModel,
  NotificationSendLogFailureModel,
  NotificationSendLogRequestModel,
  NotificationSendLogRowModel,
  NotificationSilentSummaryModel,
} from '../../../../models';
import {BackendConfigurationPnNotificationLogService} from '../../../../services';
import {
  DEFAULT_PAGE_SIZE,
  DEFAULT_PERIOD_DAYS,
  KIND_FILTER_OPTIONS,
  OUTCOME_FILTER_OPTIONS,
  SEND_LOG_PERIOD_OPTIONS,
  browserTimeZone,
  deviceDots,
  deviceIcon,
  kindMeta,
  outcomeMeta,
  periodStartUtc,
  isRowToggleClick,
  SilentBar,
  silentBars,
  untriedDevices,
} from '../../notifications.helpers';
import {bindLoad} from '../../notifications-load';

export interface SendLogFilterValue {
  periodDays: number;
  sdkSiteIds: number[];
  kinds: NotificationDispatchKind[];
  outcomes: NotificationDispatchOutcome[];
}

/** A row's device detail, fetched when the row is first opened. */
type DetailState = {status: 'loading'} | {status: 'error'} | {status: 'ready'; model: NotificationSendLogDetailModel};

/**
 * "Send log" tab (phase 2): every logged FCM send, newest first, with its per-device outcome. The row's chevron (or a
 * click on the row) opens "Firebase answer per device": the accepted count plus one line per failed or pruned device, fetched
 * on first open. Silent calendar pushes are not rows but daily counts; the "Show silent messages" toggle shows them as
 * a strip above the table. "Accepted by Firebase", never "delivered": Firebase cannot tell whether a phone got it.
 *
 * Loads on its own (the page creates it when the tab is first opened); the page's refresh button calls refresh().
 */
@Component({
  selector: 'app-notifications-send-log',
  imports: [
    DatePipe, FormsModule, MatFormField, MatIcon, MatIconButton, MatLabel, MatSlideToggle, MtxGrid, MtxSelectModule,
    NgTemplateOutlet, TranslatePipe,
  ],
  templateUrl: './notifications-send-log.component.html',
  styleUrls: [
    '../notifications-table/notifications-table.component.scss',
    '../notifications-filters/notifications-filters.component.scss',
    './notifications-send-log.component.scss',
  ],
})
export class NotificationsSendLogComponent implements OnInit, OnDestroy {
  private service = inject(BackendConfigurationPnNotificationLogService);
  private translate = inject(TranslateService);

  @ViewChild(MtxGrid, {static: true}) private grid!: MtxGrid;

  readonly periods = SEND_LOG_PERIOD_OPTIONS;
  readonly kindOptions = KIND_FILTER_OPTIONS;
  readonly outcomeOptions = OUTCOME_FILTER_OPTIONS;
  readonly kindMeta = kindMeta;
  readonly outcomeMeta = outcomeMeta;
  readonly deviceDots = deviceDots;
  readonly untriedDevices = untriedDevices;
  readonly deviceIcon = deviceIcon;

  filters: SendLogFilterValue = {periodDays: DEFAULT_PERIOD_DAYS, sdkSiteIds: [], kinds: [], outcomes: []};
  workers: CommonDictionaryModel[] = [];
  rows: NotificationSendLogRowModel[] = [];
  total = 0;
  loading = false;
  pageIndex = 0;
  pageSize = DEFAULT_PAGE_SIZE;
  sortDirection: 'asc' | 'desc' = 'desc';
  showSilent = false;
  silent: NotificationSilentSummaryModel | null = null;
  /** Days, or weeks above 90 days, so the strip fits a phone. */
  silentBars: SilentBar[] = [];
  private details = new Map<number, DetailState>();

  columns: MtxGridColumn[] = [
    {field: 'expand', header: '', width: '56px'},
    {field: 'dispatchedAtUtc', header: this.translate.stream('Sent'), sortable: true},
    {field: 'kind', header: this.translate.stream('Type')},
    {field: 'title', header: this.translate.stream('Message')},
    {field: 'workerName', header: this.translate.stream('Worker')},
    {field: 'propertyName', header: this.translate.stream('Property')},
    {field: 'devices', header: this.translate.stream('Devices')},
    {field: 'outcome', header: this.translate.stream('Outcome')},
  ];

  private rows$ = new Subject<void>();
  private silent$ = new Subject<void>();
  private options$ = new Subject<void>();
  private subs = new Subscription();

  ngOnInit(): void {
    bindLoad(this.subs, 'send log', this.rows$, () => this.service.sendLog(this.request()), (m) => {
      this.details.clear();
      this.rows = m.rows;
      this.total = m.total;
    }, (busy) => (this.loading = busy));
    bindLoad(this.subs, 'silent summary', this.silent$, () => this.service.silentSummary(this.request()),
      (m) => {
        this.silent = m;
        this.silentBars = silentBars(m.days);
      });
    bindLoad(this.subs, 'send log filter options', this.options$, () => this.service.sendLogFilterOptions(),
      (m) => (this.workers = m.workers));
    this.refresh();
  }

  ngOnDestroy(): void {
    this.subs.unsubscribe();
  }

  refresh(): void {
    this.options$.next();
    this.rows$.next();
    if (this.showSilent) {
      this.silent$.next();
    }
  }

  onFiltersChanged(): void {
    this.pageIndex = 0;
    this.rows$.next();
    if (this.showSilent) {
      this.silent$.next();
    }
  }

  onSilentToggle(on: boolean): void {
    this.showSilent = on;
    if (on) {
      this.silent$.next();
    }
  }

  onPage(event: PageEvent): void {
    this.pageIndex = event.pageIndex;
    this.pageSize = event.pageSize;
    this.rows$.next();
  }

  onSort(event: Sort): void {
    this.sortDirection = event.direction === 'asc' ? 'asc' : 'desc';
    this.pageIndex = 0;
    this.rows$.next();
  }

  request(): NotificationSendLogRequestModel {
    return {
      fromUtc: periodStartUtc(this.filters.periodDays, new Date()),
      toUtc: null,
      sdkSiteIds: this.filters.sdkSiteIds,
      kinds: this.filters.kinds,
      outcomes: this.filters.outcomes,
      sort: 'dispatchedAtUtc',
      isSortDsc: this.sortDirection === 'desc',
      offset: this.pageIndex * this.pageSize,
      pageSize: this.pageSize,
      timeZone: browserTimeZone(),
    };
  }

  isExpanded(index: number): boolean {
    return this.grid.expansionRowStates[index]?.expanded ?? false;
  }

  toggle(index: number): void {
    this.grid.toggleExpansion(index);
    const row = this.rows[index];
    if (row && this.isExpanded(index) && this.details.get(row.id)?.status !== 'ready') {
      this.loadDetail(row.id);
    }
  }

  /** A click anywhere on the row toggles it, unless it hit a control (the chevron too) or ended a text selection. */
  onRowClick({event, index}: {event: MouseEvent; index: number}): void {
    if (isRowToggleClick(event)) {
      this.toggle(index);
    }
  }

  detailModel(id: number): NotificationSendLogDetailModel | null {
    const state = this.details.get(id);
    return state?.status === 'ready' ? state.model : null;
  }

  detailFailed(id: number): boolean {
    return this.details.get(id)?.status === 'error';
  }

  /** "android Android 14": the platform and OS version the device had at send time. */
  deviceMeta(failure: NotificationSendLogFailureModel): string {
    return [failure.platform, failure.osVersion].filter(Boolean).join(' ') || '–';
  }

  /** A silent bar's height in percent of the busiest bar (at least 2 % for a bar with any push). */
  silentBarHeight(dispatches: number): number {
    const max = Math.max(0, ...this.silentBars.map((d) => d.dispatches));
    return max === 0 || dispatches === 0 ? 0 : Math.max(2, (dispatches / max) * 100);
  }

  private loadDetail(id: number): void {
    this.details.set(id, {status: 'loading'});
    // Errors are toasted by ApiBaseService (refused) or the host's interceptor (HTTP, also to Sentry).
    this.subs.add(this.service.sendLogDetail(id).subscribe({
      next: (res) => {
        if (res.success) {
          this.details.set(id, {status: 'ready', model: res.model});
        } else {
          console.error('Notification log: send log detail was refused', res.message);
          this.details.set(id, {status: 'error'});
        }
      },
      error: (e) => {
        console.error('Notification log: send log detail failed', e);
        this.details.set(id, {status: 'error'});
      },
    }));
  }
}
