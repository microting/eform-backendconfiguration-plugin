import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCard} from '@angular/material/card';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, Subscription} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {
  ControlRoundsModel,
  ControlStatusControlModel,
  ControlStatusSetModel,
  ControlStatusSetRowModel,
} from '../../models/compliance-status.models';
import {localDateString} from '../../models/compliance-rollouts.models';
import {complianceErrorText} from '../../services/compliance-errors';
import {ComplianceStatusService} from '../../services/compliance-status.service';
import {ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';
import {ComplianceStatusRoundsPanelComponent} from '../status-rounds-panel/status-rounds-panel.component';
import {ComplianceStatusSetTreeComponent} from '../status-set-tree/status-set-tree.component';

export type StatusPeriodPreset = 'ytd' | 'thisYear' | 'lastYear' | 'custom';

/** ComplianceStatusService.EarliestFrom: the server refuses a period that starts earlier. */
const EARLIEST_FROM = '2000-01-01';

/**
 * A preset as its first and last day ("yyyy-MM-dd", both included): År til dato = 1 January to today, Kalenderår =
 * 1 January to 31 December of this or last year. "Valgfri periode" has no dates of its own (null).
 */
export function resolvePeriod(preset: StatusPeriodPreset, today: Date): {from: string; to: string} | null {
  const year = today.getFullYear();
  switch (preset) {
    case 'ytd':
      return {from: `${year}-01-01`, to: localDateString(today)};
    case 'thisYear':
      return {from: `${year}-01-01`, to: `${year}-12-31`};
    case 'lastYear':
      return {from: `${year - 1}-01-01`, to: `${year - 1}-12-31`};
    default:
      return null;
  }
}

/**
 * "Status": per control set (the server sends locked sets first), Kontroller, Ejendomme, Kontrolpunkter, Udført (bar
 * and n/N), Udført %, Ikke udført and Åbne opf. for the period. A set opens into its tree ("Træ pr. ejendom"), and a
 * control's "Udført" opens its rounds in the side panel. A new period reloads the table and the open set and closes
 * the panel; while the chosen period is not valid the table is empty.
 */
@Component({
  selector: 'app-compliance-status-page',
  imports: [
    FormsModule, MatCard, TranslatePipe, ComplianceModuleTabsComponent, ComplianceStatusSetTreeComponent,
    ComplianceStatusRoundsPanelComponent,
  ],
  templateUrl: './status-page.component.html',
})
export class ComplianceStatusPageComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceStatusService);

  /** The year "Kalenderår" counts from: this one and the one before. */
  readonly year = new Date().getFullYear();

  preset: StatusPeriodPreset = 'ytd';
  from = '';
  to = '';

  sets: ControlStatusSetRowModel[] = [];
  loaded = false;
  openSetId: number | null = null;
  openSet: ControlStatusSetModel | null = null;
  rounds: ControlRoundsModel | null = null;
  error: string | null = null;

  // The newest request of each kind wins: an older answer must not overwrite a newer period's numbers.
  private setsSub?: Subscription;
  private setSub?: Subscription;
  private roundsSub?: Subscription;

  ngOnInit(): void {
    this.setPreset('ytd');
  }

  ngOnDestroy(): void {
    this.setsSub?.unsubscribe();
    this.setSub?.unsubscribe();
    this.roundsSub?.unsubscribe();
  }

  /** Fra and Til make a period the server takes: both given, from 2000, and Fra not after Til. */
  get validPeriod(): boolean {
    return !!this.from && !!this.to && this.from >= EARLIEST_FROM && this.from <= this.to;
  }

  setPreset(preset: StatusPeriodPreset): void {
    this.preset = preset;
    // "Valgfri periode" starts from the period shown so far.
    const period = resolvePeriod(preset, new Date());
    if (period) {
      this.from = period.from;
      this.to = period.to;
      this.reload();
    }
  }

  setDate(field: 'from' | 'to', value: string): void {
    this[field] = value;
    this.reload();
  }

  reload(): void {
    this.closeRounds();
    if (!this.validPeriod) {
      this.setsSub?.unsubscribe();
      this.setSub?.unsubscribe();
      this.sets = [];
      this.openSet = null;
      this.loaded = false;
      this.error = null;
      return;
    }
    this.setsSub = this.load(this.setsSub, this.service.getSets(this.from, this.to), sets => {
      this.sets = sets ?? [];
      if (this.openSetId != null && !this.sets.some(s => s.setId === this.openSetId)) {
        this.closeSet();
      }
      this.loaded = true;
    });
    if (this.openSetId != null) {
      this.loadSet(this.openSetId);
    }
  }

  toggleSet(set: ControlStatusSetRowModel): void {
    this.closeRounds();
    if (this.openSetId === set.setId) {
      this.closeSet();
      return;
    }
    this.openSetId = set.setId;
    this.openSet = null;
    this.loadSet(set.setId);
  }

  openRounds(control: ControlStatusControlModel): void {
    this.roundsSub = this.load(this.roundsSub, this.service.getRounds(control.linkId, this.from, this.to),
      rounds => (this.rounds = rounds));
  }

  closeRounds(): void {
    this.roundsSub?.unsubscribe();
    this.rounds = null;
  }

  private closeSet(): void {
    this.setSub?.unsubscribe();
    this.openSetId = null;
    this.openSet = null;
  }

  private loadSet(setId: number): void {
    this.setSub = this.load(this.setSub, this.service.getSet(setId, this.from, this.to), set => (this.openSet = set));
  }

  /**
   * One read: drops the previous one of its kind, hands a successful answer's model to `apply` and clears the error;
   * a refusal or a failed call shows the server's reason.
   */
  private load<T>(previous: Subscription | undefined, source: Observable<OperationDataResult<T>>,
                  apply: (model: T) => void): Subscription {
    previous?.unsubscribe();
    return source.subscribe({
      next: result => {
        if (result?.success) {
          this.error = null;
          apply(result.model);
        } else {
          this.error = complianceErrorText(result);
        }
      },
      error: e => (this.error = complianceErrorText(e)),
    });
  }
}
