import {DatePipe, DecimalPipe} from '@angular/common';
import {Component, Input, OnChanges} from '@angular/core';
import {TranslatePipe} from '@ngx-translate/core';
import {NotificationLogSummaryModel} from '../../../../models';
import {CHART, ChartModel, chartModel} from '../../notifications.helpers';

/**
 * Four KPI tiles and the stacked day chart (accepted / failed / expired). The chart is a plain SVG in the theme's
 * tokens; every bar carries its numbers as a <title> and the whole chart has a text label, so nothing is colour only.
 * Days are local days in the browser's zone (the server buckets by the zone the request names).
 */
@Component({
  selector: 'app-notifications-summary',
  imports: [DatePipe, DecimalPipe, TranslatePipe],
  templateUrl: './notifications-summary.component.html',
  styleUrls: ['./notifications-summary.component.scss'],
})
export class NotificationsSummaryComponent implements OnChanges {
  @Input() summary: NotificationLogSummaryModel | null = null;

  readonly chart = CHART;
  model: ChartModel = {bars: [], ticks: [], max: 0};

  ngOnChanges(): void {
    this.model = chartModel(this.summary?.days ?? []);
  }
}
