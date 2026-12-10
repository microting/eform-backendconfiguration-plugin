import {DatePipe, DecimalPipe} from '@angular/common';
import {ChangeDetectorRef, Component, ElementRef, Input, OnChanges, OnDestroy, ViewChild, inject} from '@angular/core';
import {TranslatePipe} from '@ngx-translate/core';
import {NotificationLogSummaryModel} from '../../../../models';
import {CHART, CHART_MIN_LABEL_PX, ChartModel, chartFontSize, chartModel} from '../../notifications.helpers';

/**
 * Four KPI tiles and the stacked day chart (accepted / failed / expired). The chart is a plain SVG in the theme's
 * tokens; every bar carries its numbers as a <title> and the whole chart has a text label, so nothing is colour only.
 * Days are local days in the browser's zone (the server buckets by the zone the request names).
 *
 * The SVG scales with its width, so its label size follows the rendered width (ResizeObserver): at phone width the
 * labels stay readable and fewer days are labelled.
 */
@Component({
  selector: 'app-notifications-summary',
  imports: [DatePipe, DecimalPipe, TranslatePipe],
  templateUrl: './notifications-summary.component.html',
  styleUrls: ['./notifications-summary.component.scss'],
})
export class NotificationsSummaryComponent implements OnChanges, OnDestroy {
  private cdr = inject(ChangeDetectorRef);

  @Input() summary: NotificationLogSummaryModel | null = null;

  readonly chart = CHART;
  model: ChartModel = {bars: [], ticks: [], max: 0};
  /** The label font size in viewBox units. */
  fontSize = CHART_MIN_LABEL_PX;

  private resize?: ResizeObserver;

  /** The SVG only exists once a summary arrived; observe it whenever it is (re)created. */
  @ViewChild('chartSvg') set chartSvg(ref: ElementRef<SVGSVGElement> | undefined) {
    this.resize?.disconnect();
    this.resize = undefined;
    if (!ref || typeof ResizeObserver === 'undefined') {
      return;
    }
    this.resize = new ResizeObserver((entries) => this.onChartWidth(entries[0]?.contentRect.width ?? 0));
    this.resize.observe(ref.nativeElement);
  }

  ngOnChanges(): void {
    this.rebuildModel();
  }

  ngOnDestroy(): void {
    this.resize?.disconnect();
  }

  /** Re-lays the chart for a new rendered width; nothing happens when the label size does not change. */
  onChartWidth(width: number): void {
    const fontSize = chartFontSize(width);
    if (fontSize === this.fontSize) {
      return;
    }
    this.fontSize = fontSize;
    this.rebuildModel();
    this.cdr.detectChanges();
  }

  private rebuildModel(): void {
    this.model = chartModel(this.summary?.days ?? [], this.fontSize);
  }
}
