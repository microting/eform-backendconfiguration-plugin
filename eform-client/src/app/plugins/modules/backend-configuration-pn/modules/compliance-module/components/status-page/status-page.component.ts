import {Component, Injector, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatDialog} from '@angular/material/dialog';
import {MatCard} from '@angular/material/card';
import {MatIcon} from '@angular/material/icon';
import {RouterLink} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, Subscription, finalize} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {
  ControlRoundsModel,
  ControlStatusControlModel,
  ControlStatusSetModel,
  ControlStatusSetRowModel,
  ADHOC_TASKS_URL,
} from '../../models/compliance-status.models';
import {OfficeRegistrationResultModel} from '../../models/compliance-office-registration.models';
import {localDateString} from '../../models/compliance-rollouts.models';
import {complianceErrorText, requireAnswer} from '../../services/compliance-errors';
import {ComplianceFeatureFlagsStore} from '../../services/compliance-feature-flags.store';
import {complianceErrorMessage} from '../../services/compliance-templates.service';
import {ComplianceOfficeRegistrationService} from '../../services/compliance-office-registration.service';
import {ComplianceStatusService} from '../../services/compliance-status.service';
import {ComplianceLogbookStatusPanelComponent} from '../logbook-status-panel/logbook-status-panel.component';
import {ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';
import {
  ComplianceOfficeRegistrationDialogComponent,
  OfficeRegistrationDialogData,
} from '../office-registration-dialog/office-registration-dialog.component';
import {ComplianceStatusRoundsPanelComponent} from '../status-rounds-panel/status-rounds-panel.component';
import {ComplianceStatusSetTreeComponent} from '../status-set-tree/status-set-tree.component';

/** Shown when one of the page's reads fails without a reason of its own (or never answers). */
export const STATUS_LOAD_ERROR = 'Compliance module: Status could not be loaded';

/** The page's three reads: the table, the open set and the side panel. */
type StatusRead = 'sets' | 'set' | 'rounds';

export type StatusPeriodPreset = 'ytd' | 'thisYear' | 'lastYear' | 'custom';

/** ComplianceStatusService.EarliestFrom: the server refuses a period that starts earlier. */
export const EARLIEST_FROM = '2000-01-01';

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
 * the panel; while the chosen period is not valid the table is empty. A round's red chip in the panel opens "Udfør fra
 * kontoret"; after a registration the table, the open set and the panel are read again, and the panel shows the
 * follow-ups made and the server's warnings. "Opret opfølgninger igen" does the same (see `retryFollowUps`). While
 * logbooks are on, the logbook packs sit below the sets (ComplianceLogbookStatusPanelComponent); off, it is never created.
 */
@Component({
  selector: 'app-compliance-status-page',
  imports: [
    FormsModule, MatCard, MatIcon, RouterLink, TranslatePipe, ComplianceLogbookStatusPanelComponent,
    ComplianceModuleTabsComponent, CompliancePageTitleComponent, ComplianceStatusSetTreeComponent,
    ComplianceStatusRoundsPanelComponent,
  ],
  templateUrl: './status-page.component.html',
})
export class ComplianceStatusPageComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceStatusService);
  private dialog = inject(MatDialog);
  // The office service is resolved on first use: only a retry needs it here (the dialog brings its own).
  private injector = inject(Injector);
  readonly flags = inject(ComplianceFeatureFlagsStore);

  readonly adhocUrl = ADHOC_TASKS_URL;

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
  /** The last registration from the office, shown above the panel until it closes. */
  registration: OfficeRegistrationResultModel | null = null;
  error: string | null = null;
  /** The round whose follow-ups are being made again ("Opret opfølgninger igen"). */
  retryingId: number | null = null;

  // The newest request of each kind wins: an older answer must not overwrite a newer period's numbers.
  private setsSub?: Subscription;
  private setSub?: Subscription;
  private roundsSub?: Subscription;
  private retrySub?: Subscription;
  /** The read whose failure `error` shows, or null when it shows something else (or nothing). */
  private errorFrom: StatusRead | null = null;

  ngOnInit(): void {
    this.setPreset('ytd');
  }

  ngOnDestroy(): void {
    this.setsSub?.unsubscribe();
    this.setSub?.unsubscribe();
    this.roundsSub?.unsubscribe();
    this.retrySub?.unsubscribe();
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
    this.loadSets();
  }

  private loadSets(): void {
    if (!this.validPeriod) {
      this.setsSub?.unsubscribe();
      this.setSub?.unsubscribe();
      this.sets = [];
      this.openSet = null;
      this.loaded = false;
      this.clearError();
      return;
    }
    this.setsSub = this.load('sets', this.setsSub, this.service.getSets(this.from, this.to), sets => {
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
    this.loadRounds(control.linkId);
  }

  closeRounds(): void {
    this.roundsSub?.unsubscribe();
    this.rounds = null;
    this.registration = null;
  }

  /** "Udfør fra kontoret" for one round of the open panel; a registration reloads the numbers and the panel. */
  registerFromOffice(complianceId: number): void {
    const linkId = this.rounds?.linkId;
    const data: OfficeRegistrationDialogData = {complianceId};
    this.dialog.open<ComplianceOfficeRegistrationDialogComponent, OfficeRegistrationDialogData,
      OfficeRegistrationResultModel>(ComplianceOfficeRegistrationDialogComponent, {data, minWidth: 560, maxWidth: '95vw'})
      .afterClosed().subscribe(result => {
        if (result) {
          this.reloadAfterRegistration(linkId, result);
        }
      });
  }

  /**
   * "Opret opfølgninger igen" (the registration's repeat, see IComplianceOfficeRegistrationService.RegisterAsync):
   * reloads like a registration; a failure, or no answer (`requireAnswer`), shows its error and enables the button.
   */
  retryFollowUps(complianceId: number): void {
    if (this.retryingId != null) {
      return;
    }
    const linkId = this.rounds?.linkId;
    this.retryingId = complianceId;
    this.clearError();
    this.retrySub = this.injector.get(ComplianceOfficeRegistrationService).retryFollowUps(complianceId)
      .pipe(requireAnswer(), finalize(() => (this.retryingId = null)))
      .subscribe({
        next: result => {
          if (!result?.success) {
            this.error = complianceErrorText(result);
            return;
          }
          // The round was registered before; the retry's own news is its follow-ups and warnings.
          this.reloadAfterRegistration(linkId, {...result.model, alreadyRegistered: false});
        },
        error: e => (this.error = complianceErrorText(e)),
      });
  }

  /** After a registration or a retry: the numbers, the open set and the panel are read again; the result is shown. */
  private reloadAfterRegistration(linkId: number | undefined, result: OfficeRegistrationResultModel): void {
    this.loadSets();
    if (linkId != null) {
      this.loadRounds(linkId);
    }
    this.registration = result;
  }

  private clearError(): void {
    this.error = null;
    this.errorFrom = null;
  }

  private closeSet(): void {
    this.setSub?.unsubscribe();
    this.openSetId = null;
    this.openSet = null;
  }

  private loadRounds(linkId: number): void {
    this.roundsSub = this.load('rounds', this.roundsSub, this.service.getRounds(linkId, this.from, this.to),
      rounds => (this.rounds = rounds));
  }

  private loadSet(setId: number): void {
    this.setSub = this.load('set', this.setSub, this.service.getSet(setId, this.from, this.to), set => (this.openSet = set));
  }

  /**
   * One read: drops the previous one of its kind and hands a successful answer's model to `apply`. A refusal, a
   * failed call or no answer at all (the host's interceptor completes a 404, 409 or 5xx without a value: a control
   * closed since the table was read) shows the server's reason or STATUS_LOAD_ERROR. A success clears the error
   * unless another kind of read failed, so a failed read is not hidden by the reads beside it answering later.
   */
  private load<T>(kind: StatusRead, previous: Subscription | undefined, source: Observable<OperationDataResult<T>>,
                  apply: (model: T) => void): Subscription {
    previous?.unsubscribe();
    const fail = (error: unknown) => {
      this.error = complianceErrorMessage(error) ?? STATUS_LOAD_ERROR;
      this.errorFrom = kind;
    };
    return source.pipe(requireAnswer()).subscribe({
      next: result => {
        if (!result?.success) {
          fail(result);
          return;
        }
        if (this.errorFrom == null || this.errorFrom === kind) {
          this.clearError();
        }
        apply(result.model);
      },
      error: fail,
    });
  }
}
