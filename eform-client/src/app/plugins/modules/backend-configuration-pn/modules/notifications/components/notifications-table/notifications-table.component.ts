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
  deviceCountKey,
  isRowToggleClick,
  kindMeta,
  rowDevices,
  rowKey,
  rowSend,
  rowSubtitle,
  rowTimeline,
  rowTitle,
  stateMeta,
} from '../../notifications.helpers';
import {NotificationDeviceAnswersComponent} from '../notification-device-answers/notification-device-answers.component';

/**
 * The notification rows: task reminders and the other visible pushes, sorted and paged on the server (the page
 * re-queries), with the type, the message (a push's title and subtitle are built from its subject), a status chip with
 * the last error code and the send's device dots. The row expansion shows "Firebase answer per device" of the shown
 * send next to the row's timeline (a reminder's timestamps plus every logged send; a push's send only). Accepted
 * devices are only a count in the send log, so they are one summary card. No "send again".
 *
 * A reminder and a push can share an id, so rows are identified by rowKey (kind and id): the grid's trackBy, the DOM
 * ids and the timeline cache.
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
  readonly deviceCountKey = deviceCountKey;
  readonly kindMeta = kindMeta;
  readonly rowKey = rowKey;
  readonly rowSend = rowSend;
  readonly rowDevices = rowDevices;
  readonly rowTitle = rowTitle;
  readonly rowSubtitle = rowSubtitle;
  readonly taskReminder = NotificationDispatchKind.TaskReminder;
  /** The grid's row identity: kind and id, so a reminder and a push with the same id stay two rows. */
  readonly trackRow = (_index: number, row: NotificationLogRowModel) => rowKey(row);
  /** Rendered once per expansion, by rowKey; the clock is the moment the row was opened. */
  private timelines = new Map<string, TimelineEntry[]>();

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
    const key = rowKey(row);
    let t = this.timelines.get(key);
    if (!t) {
      t = rowTimeline(row, new Date(), this.translate.instant('Unknown device'));
      this.timelines.set(key, t);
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
