import {DatePipe} from '@angular/common';
import {Component, EventEmitter, Input, Output, ViewChild, inject} from '@angular/core';
import {PageEvent} from '@angular/material/paginator';
import {Sort} from '@angular/material/sort';
import {MatIconButton} from '@angular/material/button';
import {MatIcon} from '@angular/material/icon';
import {MtxGrid, MtxGridColumn} from '@ng-matero/extensions/grid';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {NotificationDispatchKind, NotificationLogRowModel} from '../../../../models';
import {
  TimelineEntry,
  buildTimeline,
  isRowToggleClick,
  kindMeta,
  reminderSend,
  rowDevices,
  stateMeta,
} from '../../notifications.helpers';
import {NotificationDeviceAnswersComponent} from '../notification-device-answers/notification-device-answers.component';

/**
 * The notification rows: server-side paging and sorting (the page re-queries), the type, a status chip with the last
 * error code and the last send's device dots. The row expansion shows "Firebase answer per device" of the last logged
 * send next to the row's timeline (its timestamps plus every logged send). Accepted devices are only a count in the
 * send log, so they are one summary card. No "send again".
 */
@Component({
  selector: 'app-notifications-table',
  imports: [DatePipe, MatIcon, MatIconButton, MtxGrid, NotificationDeviceAnswersComponent, TranslatePipe],
  templateUrl: './notifications-table.component.html',
  styleUrls: ['./notifications-table.component.scss'],
})
export class NotificationsTableComponent {
  private translate = inject(TranslateService);

  /** New rows (page, sort or filter change) drop the cached timelines: a reused row id must not show a stale one. */
  @Input() set rows(value: NotificationLogRowModel[]) {
    this._rows = value;
    this.timelines.clear();
  }
  get rows(): NotificationLogRowModel[] {
    return this._rows;
  }
  private _rows: NotificationLogRowModel[] = [];
  @Input() total = 0;
  @Input() loading = false;
  @Input() pageIndex = 0;
  @Input() pageSize = 25;
  @Input() sortActive = 'sendAtUtc';
  @Input() sortDirection: 'asc' | 'desc' = 'desc';
  @Output() pageChanged = new EventEmitter<PageEvent>();
  @Output() sortChanged = new EventEmitter<Sort>();

  /** The grid owns the expanded state (see the template comment). */
  @ViewChild(MtxGrid, {static: true}) private grid!: MtxGrid;

  readonly stateMeta = stateMeta;
  readonly kindMeta = kindMeta;
  readonly reminderSend = reminderSend;
  readonly rowDevices = rowDevices;
  readonly taskReminder = NotificationDispatchKind.TaskReminder;
  /** Rendered once per expansion; the clock is the moment the row was opened. */
  private timelines = new Map<number, TimelineEntry[]>();

  columns: MtxGridColumn[] = [
    {field: 'expand', header: '', width: '56px'},
    {field: 'sendAtUtc', header: this.translate.stream('Planned send'), sortable: true},
    {field: 'sentAtUtc', header: this.translate.stream('Sent'), sortable: true},
    {field: 'kind', header: this.translate.stream('Type')},
    {field: 'title', header: this.translate.stream('Message'), sortable: true},
    {field: 'workerName', header: this.translate.stream('Worker')},
    {field: 'propertyName', header: this.translate.stream('Property')},
    {field: 'state', header: this.translate.stream('Status'), sortable: true},
    {field: 'attempts', header: this.translate.stream('Attempts'), sortable: true},
    {field: 'devices', header: this.translate.stream('Devices')},
  ];

  timeline(row: NotificationLogRowModel): TimelineEntry[] {
    let t = this.timelines.get(row.id);
    if (!t) {
      t = buildTimeline(row, new Date(), this.translate.instant('Unknown device'));
      this.timelines.set(row.id, t);
    }
    return t;
  }

  isExpanded(index: number): boolean {
    return this.grid.expansionRowStates[index]?.expanded ?? false;
  }

  toggle(index: number): void {
    this.grid.toggleExpansion(index);
  }

  /** A click anywhere on the row toggles it, unless it hit a link or control (the chevron too) or ended a selection. */
  onRowClick({event, index}: {event: MouseEvent; index: number}): void {
    if (isRowToggleClick(event)) {
      this.toggle(index);
    }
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
