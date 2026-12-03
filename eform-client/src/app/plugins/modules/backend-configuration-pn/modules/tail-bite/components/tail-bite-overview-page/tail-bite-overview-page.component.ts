import {DatePipe, DecimalPipe, NgFor, NgIf} from '@angular/common';
import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCardModule} from '@angular/material/card';
import {MatFormFieldModule} from '@angular/material/form-field';
import {ActivatedRoute, RouterModule} from '@angular/router';
import {MtxSelectModule} from '@ng-matero/extensions/select';
import {TranslateModule} from '@ngx-translate/core';
import {BehaviorSubject, Subscription, catchError, combineLatest, forkJoin, map, of, switchMap, tap} from 'rxjs';
import {TailBiteLocationNode, TailBiteOverview} from '../../../../models';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {dateOnlyToLocal} from '../../shared/tail-bite-dates';
import {OUTBREAK_STATUS_BADGE, OUTBREAK_STATUS_LABEL} from '../../shared/tail-bite-outbreak-status';
import {TAIL_BITE_BASE, propertyIdParam} from '../../shared/tail-bite-route';
import {
  HEAT_COLORS,
  HEAT_TOP,
  OVERVIEW_PERIODS,
  TailBiteHeatRow,
  TailBiteOverviewOutbreakRow,
  TailBiteWeeklyBar,
  heatRows,
  overviewFrom,
  overviewOutbreakRows,
  periodTotal,
  weeklyBars,
} from './tail-bite-overview';

/**
 * The Overview tab (Overblik), a tail-bite manager's landing page: four KPI cards, the "where the biting happens" heat map of
 * barns and sections per week, the open outbreaks and the bitten pigs per week. The weekly chart is plain HTML bars, like the
 * Reports tab's mat-progress-bar rows rather than an ngx-charts chart: the colours are the theme's tokens in light and dark
 * mode, and every bar carries its numbers as text for screen readers and the e2e tests.
 */
@Component({
  selector: 'app-tail-bite-overview-page',
  templateUrl: './tail-bite-overview-page.component.html',
  imports: [DatePipe, DecimalPipe, NgFor, NgIf, FormsModule, RouterModule, MatCardModule, MatFormFieldModule, MtxSelectModule, TranslateModule],
})
export class TailBiteOverviewPageComponent implements OnInit, OnDestroy {
  private service = inject(BackendConfigurationPnTailBiteService);
  private route = inject(ActivatedRoute);

  readonly periods = OVERVIEW_PERIODS;
  readonly heatColors = HEAT_COLORS;
  readonly heatTop = HEAT_TOP;
  readonly localDay = dateOnlyToLocal;
  readonly statusLabel = OUTBREAK_STATUS_LABEL;
  readonly statusBadge = OUTBREAK_STATUS_BADGE;
  readonly base = TAIL_BITE_BASE;
  private weeks$ = new BehaviorSubject(12);
  propertyId: number | null = null;
  /** Null while loading, and after a refused or failed request. */
  overview: TailBiteOverview | null = null;
  heat: TailBiteHeatRow[] = [];
  bars: TailBiteWeeklyBar[] = [];
  outbreaks: TailBiteOverviewOutbreakRow[] = [];
  /** The bitten pigs of the period; 0 shows the empty state. */
  total = 0;
  /** Something to draw in the heat map: bitten pigs in the period and barns to show them on. */
  hasHeat = false;
  /** The oldest overdue follow-up as a local date, for the date pipe. */
  oldestOverdue: Date | null = null;
  private sub?: Subscription;

  get weeks(): number {
    return this.weeks$.value;
  }

  ngOnInit(): void {
    // switchMap drops the answer of a request a newer property or period has replaced.
    this.sub = combineLatest([propertyIdParam(this.route), this.weeks$]).pipe(
      tap(([propertyId]) => {
        this.propertyId = propertyId;
        this.show(null);
      }),
      switchMap(([propertyId, weeks]) =>
        forkJoin([this.service.getOverview(propertyId, overviewFrom(weeks, new Date())), this.service.getTree(propertyId)]).pipe(
          map(([overview, tree]) => (overview?.success && tree?.success ? {overview: overview.model, nodes: tree.model.locations} : null)),
          catchError(() => of(null)),
        )),
    ).subscribe((res) => this.show(res?.overview ?? null, res?.nodes ?? []));
  }

  ngOnDestroy(): void {
    this.sub?.unsubscribe();
  }

  setWeeks(weeks: number): void {
    if (weeks !== this.weeks) {
      this.weeks$.next(weeks);
    }
  }

  private show(overview: TailBiteOverview | null, nodes: TailBiteLocationNode[] = []): void {
    this.overview = overview;
    if (!overview) {
      this.heat = [];
      this.bars = [];
      this.outbreaks = [];
      this.total = 0;
      this.hasHeat = false;
      this.oldestOverdue = null;
      return;
    }
    this.heat = heatRows(overview);
    this.bars = weeklyBars(overview.weekly);
    this.outbreaks = overviewOutbreakRows(overview.openOutbreaks, nodes);
    this.total = periodTotal(overview);
    this.hasHeat = this.total > 0 && this.heat.length > 0;
    const oldest = overview.kpis.followUpsOverdue.oldestFollowUpDate;
    this.oldestOverdue = oldest ? dateOnlyToLocal(oldest) : null;
  }
}
