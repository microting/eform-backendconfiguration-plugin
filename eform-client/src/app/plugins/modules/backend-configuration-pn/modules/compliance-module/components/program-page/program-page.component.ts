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
import {ComplianceConfirmDialogComponent, ComplianceConfirmDialogData} from '../confirm-dialog/confirm-dialog.component';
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

  /** Slet asks in a dialog (Skallen's `.dlg`); the control is deleted on its red "Slet". */
  askDelete(set: ControlSetListItemModel): void {
    this.notice = null;
    this.confirm({
      idPrefix: 'complianceControlDelete',
      title: {key: 'Compliance module: Delete "{{name}}"?', params: {name: set.name}},
      lines: [{
        helper: true,
        parts: [
          {key: 'Compliance module: The control is removed. The templates in Checklists are not changed.'},
          ...(set.rolloutId !== null ? [{key: 'Compliance module: Its setup in Planlægning stays until it is reset.'}] : []),
        ],
      }],
      confirmIcon: 'delete',
      confirmLabel: 'Delete',
    }, () => this.confirmDelete(set));
  }

  /** "Nulstil kørsel" asks in a dialog; the setup is deleted on its red "Nulstil kørsel". */
  askReset(set: ControlSetListItemModel): void {
    this.notice = null;
    this.confirm({
      idPrefix: 'complianceControlReset',
      title: {key: 'Compliance module: Reset run of "{{name}}"?', params: {name: set.name}},
      lines: [
        {parts: [
          {
            key: set.propertyCount === 1 ? 'Compliance module: Reset text one' : 'Compliance module: Reset text',
            params: {name: set.name, n: set.propertyCount},
          },
          {key: 'Compliance module: Reset history note'},
        ]},
        {helper: true, parts: [
          ...(this.isMiljoetilsyn(set) ? [] : [{key: 'Compliance module: Reset own note'}]),
          {key: 'Compliance module: Reset templates note'},
        ]},
      ],
      confirmIcon: 'restart_alt',
      confirmLabel: 'Compliance module: Reset run',
    }, () => this.confirmReset(set));
  }

  private confirm(data: ComplianceConfirmDialogData, onConfirm: () => void): void {
    this.dialog.open(ComplianceConfirmDialogComponent, {data, width: '560px', maxWidth: '95vw'})
      .afterClosed().subscribe(confirmed => {
        if (confirmed) {
          onConfirm();
        }
      });
  }

  /** Deletes the control's setup (POST rollouts/{id}/reset); the control stays, its next run is run 1. */
  confirmReset(set: ControlSetListItemModel): void {
    if (set.rolloutId === null) {
      return;
    }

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
