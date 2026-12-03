import {NgFor, NgIf} from '@angular/common';
import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCardModule} from '@angular/material/card';
import {MatFormFieldModule} from '@angular/material/form-field';
import {MatProgressBarModule} from '@angular/material/progress-bar';
import {MatIconModule} from '@angular/material/icon';
import {ActivatedRoute, RouterModule} from '@angular/router';
import {MtxSelectModule} from '@ng-matero/extensions/select';
import {TranslateModule} from '@ngx-translate/core';
import {BehaviorSubject, Subscription, catchError, combineLatest, of, switchMap, tap} from 'rxjs';
import {TAIL_BITE_FACTORS, TailBiteFactor, TailBiteFactorReport} from '../../../../models';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {TAIL_BITE_REPORT_PERIODS} from '../../shared/tail-bite-report-periods';
import {propertyIdParam} from '../../shared/tail-bite-route';
import {TailBiteActionEffectCardComponent} from '../tail-bite-action-effect-card/tail-bite-action-effect-card.component';
import {TailBiteCompareCardComponent} from '../tail-bite-compare-card/tail-bite-compare-card.component';
import {COMPLIANCE_REPORT_BASE} from '../../../compliance-report/store';

/** One bar of "What triggers outbreaks": `key` is the factor's enum name (the element ids), `percent` its share of the assessed outbreaks. */
export interface TailBiteFactorRow {
  key: string;
  label: string;
  yes: number;
  percent: number;
}

/** The report's rows in the server's order (most yes answers first). */
export function toFactorRows(report: TailBiteFactorReport): TailBiteFactorRow[] {
  return report.factors.map((f) => {
    const key = TailBiteFactor[f.factor];
    return {
      key,
      label: TAIL_BITE_FACTORS.find((d) => d.factor === f.factor)?.label ?? key,
      yes: f.yes,
      percent: report.assessed > 0 ? Math.round((100 * f.yes) / report.assessed) : 0,
    };
  });
}

/**
 * The Reports page: the authority report link, then one mat-card per report, for a tail-bite manager of the property. The first is "What triggers outbreaks".
 * The bars are mat-progress-bar rows rather than an ngx-charts chart: they take the theme's colours in light and dark mode
 * without a colour scheme of their own, and the counts are plain text the e2e tests can read.
 */
@Component({
  selector: 'app-tail-bite-reports-page',
  templateUrl: './tail-bite-reports-page.component.html',
  imports: [NgFor, NgIf, FormsModule, TailBiteActionEffectCardComponent, MatCardModule, MatFormFieldModule, MatIconModule, MatProgressBarModule, MtxSelectModule, RouterModule, TranslateModule,
    TailBiteCompareCardComponent],
})
export class TailBiteReportsPageComponent implements OnInit, OnDestroy {
  private service = inject(BackendConfigurationPnTailBiteService);
  private route = inject(ActivatedRoute);

  readonly periods = TAIL_BITE_REPORT_PERIODS;
  readonly complianceReportUrl = COMPLIANCE_REPORT_BASE;
  /** The property in the URL, for the authority report link; null until known. */
  propertyId: number | null = null;
  private months$ = new BehaviorSubject(12);
  /** Null while loading, and after a refused or failed request. */
  report: TailBiteFactorReport | null = null;
  factorRows: TailBiteFactorRow[] = [];
  private sub?: Subscription;

  get months(): number {
    return this.months$.value;
  }

  ngOnInit(): void {
    this.sub = combineLatest([propertyIdParam(this.route), this.months$]).pipe(
      tap(([propertyId]) => {
        this.propertyId = propertyId;
        this.showFactors(null);
      }),
      switchMap(([propertyId, months]) => this.service.getFactorReport(propertyId, months).pipe(catchError(() => of(null)))),
    ).subscribe((res) => this.showFactors(res?.success ? res.model : null));
  }

  ngOnDestroy(): void {
    this.sub?.unsubscribe();
  }

  setMonths(months: number): void {
    if (months !== this.months) {
      this.months$.next(months);
    }
  }

  private showFactors(report: TailBiteFactorReport | null): void {
    this.report = report;
    this.factorRows = report ? toFactorRows(report) : [];
  }
}
