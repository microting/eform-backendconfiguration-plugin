import {DecimalPipe, NgIf, PercentPipe} from '@angular/common';
import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCardModule} from '@angular/material/card';
import {MatFormFieldModule} from '@angular/material/form-field';
import {MatTableModule} from '@angular/material/table';
import {MtxSelectModule} from '@ng-matero/extensions/select';
import {TranslateModule} from '@ngx-translate/core';
import {BehaviorSubject, Subscription, catchError, of, switchMap, tap} from 'rxjs';
import {TailBiteCompareReport} from '../../../../models';
import {BackendConfigurationPnTailBiteService} from '../../../../services';

/**
 * "Compare properties" on the Reports tab: one table row per property where the caller is a tail-bite manager, over the last
 * 4, 12, 26 or 52 weeks. Unlike the other cards it does not follow the selected property, so it sits last on the page.
 */
@Component({
  selector: 'app-tail-bite-compare-card',
  templateUrl: './tail-bite-compare-card.component.html',
  imports: [DecimalPipe, NgIf, PercentPipe, FormsModule, MatCardModule, MatFormFieldModule, MatTableModule, MtxSelectModule,
    TranslateModule],
})
export class TailBiteCompareCardComponent implements OnInit, OnDestroy {
  private service = inject(BackendConfigurationPnTailBiteService);

  readonly periods = [4, 12, 26, 52].map((weeks) => ({weeks}));
  readonly columns = ['name', 'bitten', 'severe', 'shareSevere', 'per100PerWeek', 'outbreaks', 'medianDaysToClose'];
  private weeks$ = new BehaviorSubject(12);
  /** Null while loading, and after a refused or failed request. */
  report: TailBiteCompareReport | null = null;
  private sub?: Subscription;

  get weeks(): number {
    return this.weeks$.value;
  }

  ngOnInit(): void {
    this.sub = this.weeks$.pipe(
      tap(() => (this.report = null)),
      switchMap((weeks) => this.service.getCompareReport(weeks).pipe(catchError(() => of(null)))),
    ).subscribe((res) => (this.report = res?.success ? res.model : null));
  }

  ngOnDestroy(): void {
    this.sub?.unsubscribe();
  }

  setWeeks(weeks: number): void {
    if (weeks !== this.weeks) {
      this.weeks$.next(weeks);
    }
  }
}
