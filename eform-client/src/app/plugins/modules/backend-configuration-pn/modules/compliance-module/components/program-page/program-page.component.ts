import {DatePipe} from '@angular/common';
import {Component, Injector, OnInit, inject} from '@angular/core';
import {MatIconButton} from '@angular/material/button';
import {MatCard} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {ControlSetListItemModel, ControlSetModel, isMiljoetilsyn} from '../../models/compliance-control-sets.models';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {CompliancePlanningService} from '../../services/compliance-planning.service';
import {ComplianceFeatureFlagsStore} from '../../services/compliance-feature-flags.store';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {
  ComplianceControlEditorDialogComponent,
  ControlEditorDialogData,
} from '../control-editor-dialog/control-editor-dialog.component';
import {ComplianceLogbookRailComponent} from '../logbook-rail/logbook-rail.component';
import {MILJOETILSYN_URL} from '../miljoetilsyn-page/miljoetilsyn-page.component';
import {ComplianceMiljoetilsynVersionBannerComponent} from '../miljoetilsyn-version-banner/miljoetilsyn-version-banner.component';
import {COMPLIANCE_MODULE_URL, ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';

/**
 * "Program": the Kontroller list (Skallen `liste()`): Miljøtilsyn first (locked, "Kopiér til egen"), then the
 * customer's own controls with "Redigér" and Slet. Each row says what it creates and when it last ran. "Start" opens
 * the run of the control; "Nulstil kørsel" deletes its setup in Planlægning (E2b, decision E0-reset A). "Ny
 * kontrol" and "Redigér" open the two-step editor. While logbooks are on, "Logbøger" sits under the list; off, it is
 * never created.
 */
@Component({
  selector: 'app-compliance-program-page',
  imports: [
    DatePipe, MatCard, MatIcon, MatIconButton, MatTooltip, TranslatePipe, ComplianceLogbookRailComponent,
    ComplianceModuleTabsComponent,
    CompliancePageTitleComponent, ComplianceMiljoetilsynVersionBannerComponent,
  ],
  templateUrl: './program-page.component.html',
})
export class ComplianceProgramPageComponent implements OnInit {
  private service = inject(ComplianceControlSetsService);
  private dialog = inject(MatDialog);
  private injector = inject(Injector);
  private router = inject(Router);
  private planning = inject(CompliancePlanningService);
  readonly flags = inject(ComplianceFeatureFlagsStore);

  sets: ControlSetListItemModel[] = [];
  /** The control whose Slet waits for its confirmation. */
  deleting: ControlSetListItemModel | null = null;
  /** The control whose "Nulstil kørsel" waits for its confirmation. */
  resetting: ControlSetListItemModel | null = null;
  notice: {key: string; params: Record<string, unknown>} | null = null;
  error: string | null = null;

  ngOnInit(): void {
    this.loadSets();
  }

  loadSets(): void {
    this.service.getSets().pipe(requireSuccess()).subscribe({
      next: result => this.sets = result.model ?? [],
      error: e => this.showError(e),
    });
  }

  readonly isMiljoetilsyn = isMiljoetilsyn;

  /** Start: Microting's Miljøtilsyn opens its own setup (E3), every other control its run page (E2a). */
  start(set: ControlSetListItemModel): void {
    if (isMiljoetilsyn(set)) {
      this.router.navigate([MILJOETILSYN_URL]);
      return;
    }
    this.router.navigate([COMPLIANCE_MODULE_URL, 'program', 'run', set.id]);
  }

  edit(set: ControlSetListItemModel): void {
    this.error = null;
    this.service.getSet(set.id).pipe(requireSuccess()).subscribe({
      next: result => this.openEditor(result.model),
      error: e => this.showError(e),
    });
  }

  openEditor(set: ControlSetModel | null): void {
    const data: ControlEditorDialogData = {set};
    // The page's injector: the set service is provided by the module's routes, which a dialog does not see.
    this.dialog.open(ComplianceControlEditorDialogComponent, {data, injector: this.injector, width: '720px', maxWidth: '95vw'})
      .afterClosed().subscribe(id => {
        if (id) {
          this.loadSets();
        }
      });
  }

  copy(set: ControlSetListItemModel): void {
    this.error = null;
    this.service.copySet(set.id).pipe(requireSuccess()).subscribe({
      next: () => this.loadSets(),
      error: e => this.showError(e),
    });
  }

  confirmDelete(set: ControlSetListItemModel): void {
    this.deleting = null;
    this.error = null;
    this.service.deleteSet(set.id).pipe(requireSuccess()).subscribe({
      next: () => this.loadSets(),
      error: e => this.showError(e),
    });
  }

  /** "Kør Miljøtilsyn" on the version banner: Miljøtilsyn's own setup (E3), as its "Start". */
  runMiljoetilsyn(): void {
    this.router.navigate([MILJOETILSYN_URL]);
  }

  /** One confirmation at a time: Slet and "Nulstil kørsel" close each other's. */
  askDelete(set: ControlSetListItemModel): void {
    this.resetting = null;
    this.notice = null;
    this.deleting = set;
  }

  askReset(set: ControlSetListItemModel): void {
    this.deleting = null;
    this.notice = null;
    this.resetting = set;
  }

  /** Deletes the control's setup (POST rollouts/{id}/reset); the control stays, its next run is run 1. */
  confirmReset(set: ControlSetListItemModel): void {
    if (set.rolloutId === null) {
      return;
    }

    this.resetting = null;
    this.error = null;
    this.planning.resetSetup(set.rolloutId).pipe(requireSuccess()).subscribe({
      next: () => {
        this.notice = {key: 'Compliance module: The run of "{{name}}" is reset', params: {name: set.name}};
        this.loadSets();
      },
      error: e => this.showError(e),
    });
  }

  private showError(error: unknown): void {
    this.error = complianceErrorText(error);
  }
}
