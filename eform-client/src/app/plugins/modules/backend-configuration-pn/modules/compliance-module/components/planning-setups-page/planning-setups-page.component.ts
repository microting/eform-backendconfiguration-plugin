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
import {ComplianceStateChipsComponent} from '../state-chips/state-chips.component';

/**
 * "Planlægning" (Skallen `kontroller_mine.html`): the saved setups, Miljøtilsyn first, with Navn | Ejendomme |
 * Opgaver | Planlagt | Kører | Gemt. A row folds out its property cards ("Vælg din ejendom for at se og planlægge
 * opgaverne"); a card opens that property's task cards (`?rolloutId=&propertyId=`). A setup is deleted (the same
 * action as "Nulstil kørsel") after its question. There is no rename: the server has no call for it. An address that
 * names a property or a setup (`?propertyId=`, `?rolloutId=`: the run's "Gem i Planlægning") opens the property page.
 */
@Component({
  selector: 'app-compliance-planning-setups-page',
  imports: [
    MatCard, MatIcon, MatIconButton, TranslatePipe, ComplianceModuleTabsComponent, CompliancePageTitleComponent,
    CompliancePlanningPageComponent, ComplianceStateChipsComponent,
  ],
  templateUrl: './planning-setups-page.component.html',
})
export class CompliancePlanningSetupsPageComponent implements OnInit {
  private service = inject(CompliancePlanningService);
  private router = inject(Router);
  private route = inject(ActivatedRoute);

  readonly danishDateTime = danishDateTime;

  /** The property table (an address with a property or a setup) instead of the list. */
  showProperty = false;
  setups: PlanningSetupModel[] = [];
  loaded = false;
  /** The setup whose property cards are folded out. */
  openId: number | null = null;
  /** The setup whose delete waits for its question. */
  deleting: PlanningSetupModel | null = null;
  busy = false;
  error: string | null = null;
  /** The outcome of the last delete, as translation keys with their values. */
  notices: {key: string; params?: Record<string, unknown>}[] = [];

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
        if (this.openId != null && !this.setups.some(s => s.rolloutId === this.openId)) {
          this.openId = null;
        }
        this.loaded = true;
      },
      error: e => {
        this.error = complianceErrorText(e);
        this.loaded = true;
      },
    });
  }

  /** Folds a setup's property cards out, or in again. */
  toggleOpen(setup: PlanningSetupModel): void {
    this.openId = this.openId === setup.rolloutId ? null : setup.rolloutId;
  }

  /** A property's task cards, within the setup. */
  openProperty(setup: PlanningSetupModel, propertyId: number): void {
    this.router.navigate([`${COMPLIANCE_MODULE_URL}/planning`], {queryParams: {rolloutId: setup.rolloutId, propertyId}})
      .catch(() => false);
  }

  /** Every control has a start date and a group. */
  allPlanned(setup: PlanningSetupModel): boolean {
    return setup.taskCount > 0 && setup.plannedCount >= setup.taskCount;
  }

  openProgram(): void {
    this.router.navigate([`${COMPLIANCE_MODULE_URL}/program`]).catch(() => false);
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
