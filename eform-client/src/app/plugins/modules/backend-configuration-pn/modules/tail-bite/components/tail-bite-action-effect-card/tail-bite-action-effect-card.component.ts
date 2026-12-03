import {DecimalPipe, NgFor, NgIf} from '@angular/common';
import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCardModule} from '@angular/material/card';
import {MatFormFieldModule} from '@angular/material/form-field';
import {ActivatedRoute} from '@angular/router';
import {MtxSelectModule} from '@ng-matero/extensions/select';
import {TranslateModule} from '@ngx-translate/core';
import {BehaviorSubject, Subscription, catchError, combineLatest, of, switchMap, tap} from 'rxjs';
import {TailBiteActionEffectReport} from '../../../../models';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {TAIL_BITE_REPORT_PERIODS} from '../../shared/tail-bite-report-periods';
import {propertyIdParam} from '../../shared/tail-bite-route';

/**
 * The Reports tab's "Which actions work" card (owner decision D3): per action type, how many pen registrations carried it, the
 * median days to the next bite in the same pen, and how many pens were not bitten again. It shows a link, not a cause.
 */
@Component({
  selector: 'app-tail-bite-action-effect-card',
  templateUrl: './tail-bite-action-effect-card.component.html',
  imports: [DecimalPipe, NgFor, NgIf, FormsModule, MatCardModule, MatFormFieldModule, MtxSelectModule, TranslateModule],
})
export class TailBiteActionEffectCardComponent implements OnInit, OnDestroy {
  private service = inject(BackendConfigurationPnTailBiteService);
  private route = inject(ActivatedRoute);

  readonly periods = TAIL_BITE_REPORT_PERIODS;
  private months$ = new BehaviorSubject(12);
  /** Null while loading, and after a refused or failed request. */
  report: TailBiteActionEffectReport | null = null;
  private sub?: Subscription;

  get months(): number {
    return this.months$.value;
  }

  ngOnInit(): void {
    this.sub = combineLatest([propertyIdParam(this.route), this.months$]).pipe(
      tap(() => (this.report = null)),
      switchMap(([propertyId, months]) => this.service.getActionEffectReport(propertyId, months).pipe(catchError(() => of(null)))),
    ).subscribe((res) => (this.report = res?.success ? res.model : null));
  }

  ngOnDestroy(): void {
    this.sub?.unsubscribe();
  }

  setMonths(months: number): void {
    if (months !== this.months) {
      this.months$.next(months);
    }
  }
}
