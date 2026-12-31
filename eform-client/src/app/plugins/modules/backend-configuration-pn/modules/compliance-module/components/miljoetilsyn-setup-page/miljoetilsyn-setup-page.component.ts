import {Component, OnInit, inject} from '@angular/core';
import {LowerCasePipe} from '@angular/common';
import {FormsModule} from '@angular/forms';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {ActivatedRoute, Router} from '@angular/router';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {Observable} from 'rxjs';
import {
  MiljoetilsynElementGroup,
  MiljoetilsynOldTank,
  MiljoetilsynTank,
  nextTankName,
  parsePropertyIds,
} from '../../models/compliance-miljoetilsyn.models';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {ComplianceMiljoetilsynService} from '../../services/compliance-miljoetilsyn.service';
import {MILJOETILSYN_URL} from '../miljoetilsyn-page/miljoetilsyn-page.component';
import {ComplianceMiljoetilsynStepsComponent, openMiljoetilsynStep} from '../miljoetilsyn-steps/miljoetilsyn-steps.component';
import {
  ComplianceTankCloseDialogComponent,
  TankCloseDialogData,
  TankCloseDialogResult,
} from './tank-close-dialog/tank-close-dialog.component';

export const MILJOETILSYN_SETUP_LOAD_ERROR = 'Compliance miljoetilsyn: The setup could not be loaded';
export const MILJOETILSYN_SETUP_SAVE_ERROR = 'Compliance miljoetilsyn: The setup could not be saved';

/** A property of step 1 as the page edits it: the ticks as a set, the tanks as editable copies. */
export interface MiljoetilsynPropertyDraft {
  propertyId: number;
  name: string;
  on: Set<number>;
  tanks: MiljoetilsynTank[];
  oldTanks: MiljoetilsynOldTank[];
}

/**
 * Miljøtilsyn step 1 (E3, spec section 5), as Skallen's one matrix: a row per chosen property, the elements of the
 * locked set as columns under their group (Kontrolplan, Miljøteknologi), a row box that ticks the whole row, and the
 * slurry tanks (name, Åben / Lukket, alarm, Nedlæg, Genopret, "+ Tilføj beholder"). The old
 * "03. Flydelag" tanks are shown read only, "Kører i den gamle opsætning" (R3 A). "Næste: Staldafsnit" writes the ticks
 * and the tank edits and opens step 2 (E4); adding, closing and reopening a tank is written at once.
 */
@Component({
  selector: 'app-compliance-miljoetilsyn-setup-page',
  imports: [FormsModule, LowerCasePipe, MatIcon, MatTooltip, TranslatePipe, ComplianceMiljoetilsynStepsComponent],
  templateUrl: './miljoetilsyn-setup-page.component.html',
})
export class ComplianceMiljoetilsynSetupPageComponent implements OnInit {
  private service = inject(ComplianceMiljoetilsynService);
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private dialog = inject(MatDialog);
  private translate = inject(TranslateService);

  propertyIds: number[] = [];
  groups: MiljoetilsynElementGroup[] = [];
  /** The element columns in set order, read once per load; the retired ones are the row box's exception. */
  private elementIds: number[] = [];
  private retiredIds = new Set<number>();
  properties: MiljoetilsynPropertyDraft[] = [];
  loaded = false;
  saving = false;
  /** A tank call in flight: the tank buttons wait for it. */
  busyTank = false;
  error: string | null = null;

  ngOnInit(): void {
    const ids = parsePropertyIds(this.route.snapshot.queryParamMap.get('propertyIds'));
    this.propertyIds = ids;
    if (!ids.length) {
      this.router.navigate([MILJOETILSYN_URL]);
      return;
    }
    this.service.setup(ids).pipe(requireSuccess()).subscribe({
      next: result => {
        this.groups = result.model?.groups ?? [];
        const elements = this.groups.flatMap(g => g.elements);
        this.elementIds = elements.map(e => e.setTemplateId);
        this.retiredIds = new Set(elements.filter(e => e.retired).map(e => e.setTemplateId));
        this.properties = (result.model?.properties ?? []).map(p => ({
          propertyId: p.propertyId,
          name: p.name,
          on: new Set(p.elementIds),
          tanks: p.tanks.map(t => ({...t})),
          oldTanks: p.oldTanks,
        }));
        this.loaded = true;
      },
      error: e => this.error = complianceErrorText(e, MILJOETILSYN_SETUP_LOAD_ERROR),
    });
  }

  /** "Miljøtilsyn · <ejendom>" or "Miljøtilsyn · N ejendomme". */
  get subtitle(): string {
    return this.properties.length === 1
      ? this.properties[0].name
      : this.translate.instant('Compliance miljoetilsyn: {{count}} properties', {count: this.properties.length});
  }

  toggle(property: MiljoetilsynPropertyDraft, setTemplateId: number, on: boolean): void {
    if (on) {
      property.on.add(setTemplateId);
    } else {
      property.on.delete(setTemplateId);
    }
  }

  /** What the row box governs: every column, but the retired Fodersystem only where the property already has it. */
  private rowIds(property: MiljoetilsynPropertyDraft): number[] {
    return this.retiredIds.size
      ? this.elementIds.filter(id => !this.retiredIds.has(id) || property.on.has(id))
      : this.elementIds;
  }

  /** Every element of the row is ticked. */
  rowFull(property: MiljoetilsynPropertyDraft): boolean {
    const ids = this.rowIds(property);
    return ids.length > 0 && ids.every(id => property.on.has(id));
  }

  /** Some, not all: the row box shows the dash. */
  rowPartial(property: MiljoetilsynPropertyDraft): boolean {
    return !this.rowFull(property) && this.elementIds.some(id => property.on.has(id));
  }

  /** The row box: every element of the property on, or none (the retired one is only cleared, never newly ticked). */
  toggleRow(property: MiljoetilsynPropertyDraft, on: boolean): void {
    property.on = new Set(on ? this.rowIds(property) : []);
  }

  openTanks(property: MiljoetilsynPropertyDraft): number {
    return property.tanks.filter(t => !t.closedAt).length;
  }

  closedTanks(property: MiljoetilsynPropertyDraft): number {
    return property.tanks.filter(t => t.closedAt).length;
  }

  /** "+ Tilføj beholder": an open tank without alarm named "Gyllebeholder N", written at once. */
  addTank(property: MiljoetilsynPropertyDraft): void {
    const base = this.translate.instant('Compliance miljoetilsyn: Slurry tank');
    const name = nextTankName(property.tanks.map(x => x.name), base);
    this.runTank(this.service.createTank(property.propertyId, {name, isOpen: true, hasAlarm: false}), result => {
      property.tanks.push({
        id: result.model, name, isOpen: true, hasAlarm: false, closedAt: null, closedReason: null, hasHadControl: false,
      });
    });
  }

  /** "Nedlæg": asks for an optional reason, then closes the tank and its controls now. */
  closeTank(tank: MiljoetilsynTank): void {
    this.dialog.open<ComplianceTankCloseDialogComponent, TankCloseDialogData, TankCloseDialogResult>(
      ComplianceTankCloseDialogComponent, {data: {name: tank.name}, minWidth: 420, maxWidth: '95vw'})
      .afterClosed().subscribe(answer => {
        if (!answer) {
          return;
        }
        this.runTank(this.service.closeTank(tank.id, answer.reason), () => {
          tank.closedAt = new Date().toISOString();
          tank.closedReason = answer.reason;
        });
      });
  }

  reopenTank(tank: MiljoetilsynTank): void {
    this.runTank(this.service.reopenTank(tank.id), () => {
      tank.closedAt = null;
      tank.closedReason = null;
    });
  }

  /** The day a tank was closed, as Danish dates read ("3.1.2027"). */
  closedOn(tank: MiljoetilsynTank): string {
    return tank.closedAt ? new Date(tank.closedAt).toLocaleDateString('da-DK') : '';
  }

  /** "Næste: Staldafsnit": the ticks and the open tanks' edits of every property, then step 2. */
  save(): void {
    this.saving = true;
    this.error = null;
    // In the set's order, as the columns.
    const order = this.elementIds;
    this.service.save({
      properties: this.properties.map(p => ({
        propertyId: p.propertyId,
        elementIds: order.filter(id => p.on.has(id)),
        tanks: p.tanks.filter(t => !t.closedAt).map(t => ({id: t.id, name: t.name.trim(), isOpen: t.isOpen, hasAlarm: t.hasAlarm})),
      })),
    }).pipe(requireSuccess()).subscribe({
      next: () => {
        this.saving = false;
        openMiljoetilsynStep(this.router, 2, this.propertyIds);
      },
      error: e => {
        this.saving = false;
        this.error = complianceErrorText(e, MILJOETILSYN_SETUP_SAVE_ERROR);
      },
    });
  }

  cancel(): void {
    this.router.navigate([MILJOETILSYN_URL]);
  }

  private runTank<T extends {success?: boolean}>(call: Observable<T>, done: (result: T) => void): void {
    this.busyTank = true;
    this.error = null;
    call.pipe(requireSuccess()).subscribe({
      next: result => {
        this.busyTank = false;
        done(result);
      },
      error: e => {
        this.busyTank = false;
        this.error = complianceErrorText(e);
      },
    });
  }
}
