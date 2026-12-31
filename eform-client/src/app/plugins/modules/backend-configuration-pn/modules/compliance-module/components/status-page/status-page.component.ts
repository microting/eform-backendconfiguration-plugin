import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {MatCard} from '@angular/material/card';
import {MatIcon} from '@angular/material/icon';
import {ActivatedRoute, ParamMap, Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Subscription} from 'rxjs';
import {ControlStatusSetRowModel} from '../../models/compliance-status.models';
import {localDateString} from '../../models/compliance-rollouts.models';
import {ComplianceFeatureFlagsStore} from '../../services/compliance-feature-flags.store';
import {requireAnswer} from '../../services/compliance-errors';
import {complianceErrorMessage} from '../../services/compliance-templates.service';
import {ComplianceStatusService} from '../../services/compliance-status.service';
import {ComplianceLogbookStatusPanelComponent} from '../logbook-status-panel/logbook-status-panel.component';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';
import {ComplianceStatusPeriodComponent} from '../status-period/status-period.component';
import {ComplianceStatusSetTreeComponent} from '../status-set-tree/status-set-tree.component';

/** Shown when one of the page's reads fails without a reason of its own (or never answers). */
export const STATUS_LOAD_ERROR = 'Compliance module: Status could not be loaded';

export type StatusPeriodPreset = 'ytd' | 'thisYear' | 'lastYear' | 'custom';

/** ComplianceStatusService.EarliestFrom: the server refuses a period that starts earlier. */
export const EARLIEST_FROM = '2000-01-01';

/** The chosen period of a Status page; also its query (?preset=&from=&to=). */
export interface StatusPeriod {
  preset: StatusPeriodPreset;
  from: string;
  to: string;
}

/** Fra and Til make a period the server takes: both given, from 2000, and Fra not after Til. */
export function isValidPeriod(from: string, to: string): boolean {
  return !!from && !!to && from >= EARLIEST_FROM && from <= to;
}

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
 * The period of a Status page from its query (?preset=&from=&to=), so a set's page and the list agree: a preset is
 * resolved against `today`, "custom" takes its own dates, anything else (or nothing) is "År til dato".
 */
export function periodFromParams(params: ParamMap, today: Date): StatusPeriod {
  const preset = params.get('preset') as StatusPeriodPreset | null;
  if (preset === 'custom') {
    return {preset, from: params.get('from') ?? '', to: params.get('to') ?? ''};
  }
  const chosen = preset === 'thisYear' || preset === 'lastYear' ? preset : 'ytd';
  return {preset: chosen, ...resolvePeriod(chosen, today)!};
}

/**
 * "Status": the list of control sets (the server sends locked sets first): Kontroller, Ejendomme, Kontrolpunkter
 * ("Ikke kørt endnu" while the set has properties but no control point), Udført (bar and n/N), Udført %, Ikke udført
 * and Åbne opf. for the period. A set's row (or its chevron) drills into its own page, `status/:setId`
 * (ComplianceStatusSetPageComponent), carrying the period. A new period reloads the table; while the chosen period
 * is not valid the table is empty. While logbooks are on, the logbook packs sit below the sets
 * (ComplianceLogbookStatusPanelComponent); off, it is never created.
 */
@Component({
  selector: 'app-compliance-status-page',
  imports: [
    MatCard, MatIcon, TranslatePipe, ComplianceLogbookStatusPanelComponent, ComplianceModuleTabsComponent,
    CompliancePageTitleComponent, ComplianceStatusPeriodComponent, ComplianceStatusSetTreeComponent,
  ],
  templateUrl: './status-page.component.html',
})
export class ComplianceStatusPageComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceStatusService);
  private router = inject(Router);
  private route = inject(ActivatedRoute);
  readonly flags = inject(ComplianceFeatureFlagsStore);

  period: StatusPeriod = {preset: 'ytd', from: '', to: ''};

  sets: ControlStatusSetRowModel[] = [];
  loaded = false;
  error: string | null = null;

  // The newest request wins: an older answer must not overwrite a newer period's numbers.
  private setsSub?: Subscription;

  ngOnInit(): void {
    this.period = periodFromParams(this.route.snapshot.queryParamMap, new Date());
    this.reload();
  }

  ngOnDestroy(): void {
    this.setsSub?.unsubscribe();
  }

  get validPeriod(): boolean {
    return isValidPeriod(this.period.from, this.period.to);
  }

  setPreset(preset: StatusPeriodPreset): void {
    // "Valgfri periode" starts from the period shown so far.
    const resolved = resolvePeriod(preset, new Date());
    this.period = {...(resolved ?? this.period), preset};
    if (resolved) {
      this.reload();
    }
  }

  setDate(field: 'from' | 'to', value: string): void {
    this.period = {...this.period, [field]: value};
    this.reload();
  }

  /** The set's own page: a child route, so the browser's back button returns to the list. */
  openSet(set: ControlStatusSetRowModel): void {
    void this.router.navigate([COMPLIANCE_MODULE_URL, 'status', set.setId],
      {queryParams: this.period});
  }

  reload(): void {
    this.setsSub?.unsubscribe();
    if (!this.validPeriod) {
      this.sets = [];
      this.loaded = false;
      this.error = null;
      return;
    }
    this.setsSub = this.service.getSets(this.period.from, this.period.to).pipe(requireAnswer()).subscribe({
      next: result => {
        if (!result?.success) {
          this.fail(result);
          return;
        }
        this.error = null;
        this.sets = result.model ?? [];
        this.loaded = true;
      },
      error: e => this.fail(e),
    });
  }

  /** A refusal, a failed call or no answer at all shows the server's reason or STATUS_LOAD_ERROR. */
  private fail(error: unknown): void {
    this.error = complianceErrorMessage(error) ?? STATUS_LOAD_ERROR;
  }
}
