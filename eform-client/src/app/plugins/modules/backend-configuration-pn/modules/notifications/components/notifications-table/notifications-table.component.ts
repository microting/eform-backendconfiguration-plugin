import {DatePipe} from '@angular/common';
import {Component, EventEmitter, Input, Output, inject} from '@angular/core';
import {PageEvent} from '@angular/material/paginator';
import {Sort} from '@angular/material/sort';
import {MatIcon} from '@angular/material/icon';
import {MtxGrid, MtxGridColumn} from '@ng-matero/extensions/grid';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {NotificationLogRowModel} from '../../../../models';
import {TimelineEntry, buildTimeline, stateMeta} from '../../notifications.helpers';

/**
 * The notification rows: server-side paging and sorting (the page re-queries), a status chip with the last error code,
 * and a row expansion with the row's timeline built from its own timestamps. No per-device outcome and no "send again"
 * in phase 1.
 */
@Component({
  selector: 'app-notifications-table',
  imports: [DatePipe, MatIcon, MtxGrid, TranslatePipe],
  templateUrl: './notifications-table.component.html',
  styleUrls: ['./notifications-table.component.scss'],
})
export class NotificationsTableComponent {
  private translate = inject(TranslateService);

  @Input() rows: NotificationLogRowModel[] = [];
  @Input() total = 0;
  @Input() loading = false;
  @Input() pageIndex = 0;
  @Input() pageSize = 25;
  @Input() sortActive = 'sendAtUtc';
  @Input() sortDirection: 'asc' | 'desc' = 'desc';
  @Output() pageChanged = new EventEmitter<PageEvent>();
  @Output() sortChanged = new EventEmitter<Sort>();

  readonly stateMeta = stateMeta;
  /** Rendered once per expansion; the clock is the moment the row was opened. */
  private timelines = new Map<number, TimelineEntry[]>();

  columns: MtxGridColumn[] = [
    {field: 'sendAtUtc', header: this.translate.stream('Planned send'), sortable: true, showExpand: true},
    {field: 'sentAtUtc', header: this.translate.stream('Sent'), sortable: true},
    {field: 'title', header: this.translate.stream('Message'), sortable: true},
    {field: 'workerName', header: this.translate.stream('Worker')},
    {field: 'propertyName', header: this.translate.stream('Property')},
    {field: 'state', header: this.translate.stream('Status'), sortable: true},
    {field: 'attempts', header: this.translate.stream('Attempts'), sortable: true},
  ];

  timeline(row: NotificationLogRowModel): TimelineEntry[] {
    let t = this.timelines.get(row.id);
    if (!t) {
      t = buildTimeline(row, new Date());
      this.timelines.set(row.id, t);
    }
    return t;
  }

  onPage(event: PageEvent): void {
    this.timelines.clear();
    this.pageChanged.emit(event);
  }

  onSort(event: Sort): void {
    this.timelines.clear();
    this.sortChanged.emit(event);
  }
}
