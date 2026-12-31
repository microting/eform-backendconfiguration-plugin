import {Component, OnInit, inject} from '@angular/core';
import {MatIconButton} from '@angular/material/button';
import {MatCard} from '@angular/material/card';
import {MatIcon} from '@angular/material/icon';
import {ActivatedRoute, Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {danishDateTime} from '../../models/compliance-rollouts.models';
import {PlanningSetupModel} from '../../models/compliance-planning.models';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {CompliancePlanningService} from '../../services/compliance-planning.service';
import {COMPLIANCE_MODULE_URL, ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';
import {CompliancePlanningPageComponent} from '../planning-page/planning-page.component';

/** A status chip of a setup's row: its translation key, count and workspace badge colour. */
export interface SetupChip {
  key: string;
  n: number;
  badge: string;
}

/**
 * The chips of the "Status" column: "n kører", "n på pause", and the not started ones ("Ikke startet" when nothing
 * else is going on); "Ingen opgaver" for a setup without live controls.
 */
export function statusChips(setup: PlanningSetupModel): SetupChip[] {
  const chips: SetupChip[] = [];
  if (setup.runningCount) {
    chips.push({key: 'Compliance setups: {{n}} running', n: setup.runningCount, badge: 'badge-success'});
  }
  if (setup.pausedCount) {
    chips.push({key: 'Compliance setups: {{n}} paused', n: setup.pausedCount, badge: 'badge-warning'});
  }
  if (setup.notStartedCount) {
    chips.push({
      key: chips.length ? 'Compliance setups: {{n}} not started' : 'Compliance setups: Not started',
      n: setup.notStartedCount, badge: 'badge-neutral',
    });
  }
  return chips.length ? chips : [{key: 'Compliance setups: No controls', n: 0, badge: 'badge-neutral'}];
}

/**
 * "Planlægning" (E2, Skallen `kontroller_mine.html`): the saved setups, Miljøtilsyn first, with their properties,
 * tasks, status and when they were last saved. A row opens the setup's controls one property at a time (today's
 * property table, `?rolloutId=`); the ticked setups are started with "Start planlagte"; a setup is deleted (the same
 * action as "Nulstil kørsel") after its question. An address that names a property or a setup (`?propertyId=`,
 * `?rolloutId=`: the way back from "Områder", or the run's "Gem i Planlægning") opens the property table, as before.
 */
@Component({
  selector: 'app-compliance-planning-setups-page',
  imports: [
    MatCard, MatIcon, MatIconButton, TranslatePipe, ComplianceModuleTabsComponent, CompliancePageTitleComponent,
    CompliancePlanningPageComponent,
  ],
  templateUrl: './planning-setups-page.component.html',
})
export class CompliancePlanningSetupsPageComponent implements OnInit {
  private service = inject(CompliancePlanningService);
  private router = inject(Router);
  private route = inject(ActivatedRoute);

  readonly statusChips = statusChips;
  readonly danishDateTime = danishDateTime;

  /** The property table (an address with a property or a setup) instead of the list. */
  showProperty = false;
  setups: PlanningSetupModel[] = [];
  loaded = false;
  selected = new Set<number>();
  /** The setup whose delete waits for its question. */
  deleting: PlanningSetupModel | null = null;
  busy = false;
  error: string | null = null;
  /** The outcome of the last "Start planlagte" or delete, as translation keys with their values. */
  notices: {key: string; params?: Record<string, unknown>}[] = [];
  failures: string[] = [];

  ngOnInit(): void {
    this.route.queryParamMap.subscribe(params => {
      const showProperty = params.has('propertyId') || params.has('rolloutId');
      if (showProperty === this.showProperty && this.loaded) {
        return;
      }
      this.showProperty = showProperty;
      if (!showProperty) {
        this.reload();
      }
    });
  }

  reload(): void {
    this.service.getSetups().pipe(requireSuccess()).subscribe({
      next: result => {
        this.setups = result.model ?? [];
        const ids = new Set(this.setups.map(s => s.rolloutId));
        this.selected = new Set([...this.selected].filter(id => ids.has(id)));
        this.loaded = true;
      },
      error: e => {
        this.error = complianceErrorText(e);
        this.loaded = true;
      },
    });
  }

  toggle(setup: PlanningSetupModel): void {
    if (!this.selected.delete(setup.rolloutId)) {
      this.selected.add(setup.rolloutId);
    }
  }

  get allSelected(): boolean {
    return this.setups.length > 0 && this.selected.size === this.setups.length;
  }

  toggleAll(): void {
    this.selected = this.allSelected ? new Set() : new Set(this.setups.map(s => s.rolloutId));
  }

  /** The setup's controls, on its first property. */
  open(setup: PlanningSetupModel): void {
    const propertyId = setup.properties[0]?.propertyId ?? null;
    this.router.navigate([`${COMPLIANCE_MODULE_URL}/planning`], {queryParams: {rolloutId: setup.rolloutId, propertyId}})
      .catch(() => false);
  }

  openProgram(): void {
    this.router.navigate([`${COMPLIANCE_MODULE_URL}/program`]).catch(() => false);
  }

  startPlanned(): void {
    const rolloutIds = this.setups.filter(s => this.selected.has(s.rolloutId)).map(s => s.rolloutId);
    if (!rolloutIds.length || this.busy) {
      return;
    }
    this.begin();
    this.service.startPlanned(rolloutIds).pipe(requireSuccess()).subscribe({
      next: result => {
        const model = result.model ?? {started: 0, notPlanned: 0, failures: []};
        this.notices.push({
          key: model.started === 1 ? 'Compliance setups: 1 task started' : 'Compliance setups: {{n}} tasks started',
          params: {n: model.started},
        });
        if (model.notPlanned) {
          this.notices.push({key: 'Compliance setups: {{n}} without a group not started', params: {n: model.notPlanned}});
        }
        this.failures = model.failures ?? [];
        this.selected.clear();
        this.end();
      },
      error: e => this.fail(e),
    });
  }

  askDelete(setup: PlanningSetupModel): void {
    this.deleting = setup;
  }

  confirmDelete(): void {
    const setup = this.deleting;
    this.deleting = null;
    if (!setup || this.busy) {
      return;
    }
    this.begin();
    this.service.resetSetup(setup.rolloutId).pipe(requireSuccess()).subscribe({
      next: () => {
        this.notices.push({key: 'Compliance setups: "{{name}}" is deleted', params: {name: setup.name}});
        this.end();
      },
      error: e => this.fail(e),
    });
  }

  private begin(): void {
    this.busy = true;
    this.error = null;
    this.notices = [];
    this.failures = [];
  }

  private end(): void {
    this.busy = false;
    this.reload();
  }

  private fail(error: unknown): void {
    this.error = complianceErrorText(error);
    this.end();
  }
}
