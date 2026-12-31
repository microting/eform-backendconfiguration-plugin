import {Component, Injector, OnDestroy, OnInit, ViewChild, inject} from '@angular/core';
import {MatAnchor, MatButton} from '@angular/material/button';
import {MatDialog} from '@angular/material/dialog';
import {MatCard} from '@angular/material/card';
import {MatIcon} from '@angular/material/icon';
import {ActivatedRoute, Router, RouterLink} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, Subscription, finalize} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {
  ADHOC_TASKS_URL,
  ControlRoundsModel,
  ControlStatusControlModel,
  ControlStatusSetModel,
  percentText,
  statusTone,
} from '../../models/compliance-status.models';
import {OfficeRegistrationResultModel} from '../../models/compliance-office-registration.models';
import {complianceErrorText, requireAnswer} from '../../services/compliance-errors';
import {complianceErrorMessage} from '../../services/compliance-templates.service';
import {ComplianceOfficeRegistrationService} from '../../services/compliance-office-registration.service';
import {ComplianceStatusService} from '../../services/compliance-status.service';
import {COMPLIANCE_MODULE_URL, ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';
import {
  ComplianceOfficeRegistrationDialogComponent,
  OfficeRegistrationDialogData,
} from '../office-registration-dialog/office-registration-dialog.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';
import {
  STATUS_LOAD_ERROR,
  StatusPeriod,
  StatusPeriodPreset,
  isValidPeriod,
  periodFromParams,
  resolvePeriod,
} from '../status-page/status-page.component';
import {ComplianceStatusPeriodComponent} from '../status-period/status-period.component';
import {ComplianceStatusRoundsPanelComponent} from '../status-rounds-panel/status-rounds-panel.component';
import {ComplianceStatusSetTreeComponent} from '../status-set-tree/status-set-tree.component';

/** The page's two reads: the open set and the side panel. */
type StatusRead = 'set' | 'rounds';

/** One "Kontrolområde" card of the summary: the group's numbers over every property, and its areas'. */
export interface StatusAreaSummary {
  name: string;
  done: number;
  due: number;
  percent: number | null;
  areas: {name: string; percent: number | null}[];
}

function percentOf(done: number, due: number): number | null {
  return due > 0 ? Math.round((done * 100) / due) : null;
}

/** The groups of every property of the set, summed by group name (the server's order of first appearance). */
export function summarizeAreas(set: ControlStatusSetModel | null): StatusAreaSummary[] {
  const groups = new Map<string, {done: number; due: number; areas: Map<string, {done: number; due: number}>}>();
  for (const property of set?.properties ?? []) {
    for (const group of property.groups) {
      const entry = groups.get(group.name) ?? {done: 0, due: 0, areas: new Map()};
      entry.done += group.numbers.done;
      entry.due += group.numbers.due;
      for (const area of group.areas.filter(a => !a.missing)) {
        const sum = entry.areas.get(area.name) ?? {done: 0, due: 0};
        sum.done += area.numbers.done;
        sum.due += area.numbers.due;
        entry.areas.set(area.name, sum);
      }
      groups.set(group.name, entry);
    }
  }
  return Array.from(groups, ([name, g]) => ({
    name, done: g.done, due: g.due, percent: percentOf(g.done, g.due),
    areas: Array.from(g.areas, ([areaName, a]) => ({name: areaName, percent: percentOf(a.done, a.due)})),
  }));
}

/**
 * One control set's page, `status/:setId` (a child route of the Status tab, so the browser's back button returns to
 * the list; the period travels as ?preset=&from=&to=). "Alle kontroller" goes back; "Periode"; the KPI tiles (udført
 * %, kontroller udført, mangler, åbne opfølgninger); one summary card per control area; and the tree card
 * ("Træ pr. ejendom") with "Fold alle ud" / "Fold alle sammen" and its legend. A control's "Udført" opens its rounds in
 * the side panel; a round's red chip opens "Udfør fra kontoret", after which the set and the panel are read again and
 * the panel shows the follow-ups made and the server's warnings ("Opret opfølgninger igen" does the same, see
 * `retryFollowUps`). A new period reloads the set and closes the panel.
 */
@Component({
  selector: 'app-compliance-status-set-page',
  imports: [
    MatAnchor, MatButton, MatCard, MatIcon, RouterLink, TranslatePipe, ComplianceModuleTabsComponent, CompliancePageTitleComponent,
    ComplianceStatusPeriodComponent, ComplianceStatusRoundsPanelComponent, ComplianceStatusSetTreeComponent,
  ],
  templateUrl: './status-set-page.component.html',
})
export class ComplianceStatusSetPageComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceStatusService);
  private dialog = inject(MatDialog);
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  // The office service is resolved on first use: only a retry needs it here (the dialog brings its own).
  private injector = inject(Injector);

  readonly adhocUrl = ADHOC_TASKS_URL;
  readonly listUrl = `${COMPLIANCE_MODULE_URL}/status`;
  readonly percentText = percentText;
  readonly tone = statusTone;

  @ViewChild(ComplianceStatusSetTreeComponent) tree?: ComplianceStatusSetTreeComponent;

  setId = 0;
  /** The chosen period; it is also the query of this page's URL and of the way back. */
  period: StatusPeriod = {preset: 'ytd', from: '', to: ''};

  openSet: ControlStatusSetModel | null = null;
  summary: StatusAreaSummary[] = [];
  rounds: ControlRoundsModel | null = null;
  /** The last registration from the office, shown above the panel until it closes. */
  registration: OfficeRegistrationResultModel | null = null;
  error: string | null = null;
  /** The round whose follow-ups are being made again ("Opret opfølgninger igen"). */
  retryingId: number | null = null;

  // The newest request of each kind wins: an older answer must not overwrite a newer period's numbers.
  private setSub?: Subscription;
  private roundsSub?: Subscription;
  private retrySub?: Subscription;
  /** The read whose failure `error` shows, or null when it shows something else (or nothing). */
  private errorFrom: StatusRead | null = null;

  ngOnInit(): void {
    this.setId = Number(this.route.snapshot.paramMap.get('setId'));
    if (!Number.isInteger(this.setId) || this.setId <= 0) {
      // Not a set id (a typed URL): back to the list instead of reading set NaN.
      void this.router.navigate([this.listUrl]);
      return;
    }
    this.period = periodFromParams(this.route.snapshot.queryParamMap, new Date());
    this.reload();
  }

  ngOnDestroy(): void {
    this.setSub?.unsubscribe();
    this.roundsSub?.unsubscribe();
    this.retrySub?.unsubscribe();
  }

  get validPeriod(): boolean {
    return isValidPeriod(this.period.from, this.period.to);
  }

  /** The preset is always kept (and put in the URL); the set is read only when the period resolves. */
  setPreset(preset: StatusPeriodPreset): void {
    // "Valgfri periode" starts from the period shown so far.
    const resolved = resolvePeriod(preset, new Date());
    this.period = {...(resolved ?? this.period), preset};
    if (resolved) {
      this.reload();
    } else {
      this.syncUrl();
    }
  }

  setDate(field: 'from' | 'to', value: string): void {
    this.period = {...this.period, [field]: value};
    this.reload();
  }

  reload(): void {
    this.syncUrl();
    this.closeRounds();
    this.loadSet();
  }

  /** The URL keeps the period (replaced, not pushed: back still leaves the page in one step). */
  private syncUrl(): void {
    void this.router.navigate([], {relativeTo: this.route, queryParams: this.period, replaceUrl: true});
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

  /** After a registration or a retry: the set and the panel are read again; the result is shown. */
  private reloadAfterRegistration(linkId: number | undefined, result: OfficeRegistrationResultModel): void {
    this.loadSet();
    if (linkId != null) {
      this.loadRounds(linkId);
    }
    this.registration = result;
  }

  private clearError(): void {
    this.error = null;
    this.errorFrom = null;
  }

  private loadSet(): void {
    if (!this.validPeriod) {
      this.setSub?.unsubscribe();
      this.openSet = null;
      this.summary = [];
      this.clearError();
      return;
    }
    this.setSub = this.load('set', this.setSub, this.service.getSet(this.setId, this.period.from, this.period.to), set => {
      this.openSet = set;
      this.summary = summarizeAreas(set);
    });
  }

  loadRounds(linkId: number): void {
    this.roundsSub = this.load('rounds', this.roundsSub, this.service.getRounds(linkId, this.period.from, this.period.to),
      rounds => (this.rounds = rounds));
  }

  /**
   * One read: drops the previous one of its kind and hands a successful answer's model to `apply`. A refusal, a
   * failed call or no answer at all (the host's interceptor completes a 404, 409 or 5xx without a value: a control
   * closed since the page was read) shows the server's reason or STATUS_LOAD_ERROR. A success clears the error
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
