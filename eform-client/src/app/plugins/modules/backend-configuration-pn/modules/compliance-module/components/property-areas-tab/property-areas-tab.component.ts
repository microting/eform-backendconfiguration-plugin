import {Component, EventEmitter, Input, OnChanges, Output, SimpleChanges, inject} from '@angular/core';
import {DatePipe} from '@angular/common';
import {FormsModule} from '@angular/forms';
import {MatDialog} from '@angular/material/dialog';
import {MatTooltip} from '@angular/material/tooltip';
import {Router} from '@angular/router';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {Observable, finalize} from 'rxjs';
import {LOCATION_MODULE_NAME_KEYS} from '../../../tail-bite/shared/tail-bite-tree';
import {AreaTypeModel} from '../../models/compliance-area-types.models';
import {
  LocationModule,
  PropertyLocationCreateModel,
  PropertyLocationKind,
  PropertyLocationModel,
} from '../../models/compliance-locations.models';
import {MiljoetilsynTank, nextTankName} from '../../models/compliance-miljoetilsyn.models';
import {PropertyCardClosedAreaModel, REOPEN_BLOCK_KEYS} from '../../models/compliance-property-card.models';
import {ComplianceAreaTypesService} from '../../services/compliance-area-types.service';
import {complianceErrorText, requireAnswer, requireSuccess} from '../../services/compliance-errors';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {ComplianceMiljoetilsynService} from '../../services/compliance-miljoetilsyn.service';
import {CompliancePropertyCardService} from '../../services/compliance-property-card.service';
import {AREA_TYPES_LINK} from '../area-matrix-page/area-matrix-page.component';
import {nameWithDesignation, suggestDesignation} from '../locations-tree/area-name-suggestion';
import {
  AreaTypeGroup,
  LOCATION_KINDS,
  LOCATION_KIND_LABELS,
  LocationRow,
  flattenLocations,
  groupByKind,
  typeChangesUsedKind,
} from '../locations-tree/locations-tree.component';
import {
  ComplianceTankCloseDialogComponent,
  TankCloseDialogData,
  TankCloseDialogResult,
} from '../miljoetilsyn-setup-page/tank-close-dialog/tank-close-dialog.component';
import {PROPERTY_SETUP_URL} from '../properties-page/properties-page.component';

/** The app columns of Skallen's table, as on Områder: Compliance and Halebid. */
export const AREA_TAB_MODULES: readonly LocationModule[] = [LocationModule.Compliance, LocationModule.TailBite];

/** A closed area as "Afsluttede (n)" shows it, indented under the closed area above it. */
export interface ClosedRow {
  area: PropertyCardClosedAreaModel;
  depth: number;
}

/** The depth of each closed area: one more than the closed area above it in the list. */
export function closedRows(areas: PropertyCardClosedAreaModel[]): ClosedRow[] {
  const depths = new Map<number, number>();
  return areas.map(area => {
    const above = area.parentId === null ? undefined : depths.get(area.parentId);
    const depth = above === undefined ? 0 : above + 1;
    depths.set(area.id, depth);
    return {area, depth};
  });
}

/** What an app column shows on a row: "–" where the area cannot be used in the app, else a box. */
export interface AppCell {
  module: LocationModule;
  shown: boolean;
  checked: boolean;
  /** The server refuses the change: not allowed here, or the area's only module. */
  disabled: boolean;
}

/**
 * The row's box for an app column. Halebid is "–" outside Stalde unless the area already uses it; a module the area
 * may not use (closed upward, Halebid not set up) is disabled, and so is the only module the area uses.
 */
export function appCell(location: PropertyLocationModel, module: LocationModule): AppCell {
  const used = location.modules ?? [];
  const allowed = location.allowedModules ?? used;
  const checked = used.includes(module);
  const shown = checked || module !== LocationModule.TailBite || location.kind === PropertyLocationKind.Stable;
  return {
    module, shown, checked,
    disabled: !allowed.includes(module) || (checked && used.length === 1),
  };
}

/**
 * "afviger": the area's Compliance/Halebid differ from its type's defaults, counting only the apps it may use (a
 * default it cannot have is no deviation). Null when it does not differ or has no type; else the modules "Brug
 * standard" writes: the type's defaults on those apps, every other module the area uses kept.
 */
export function standardModules(location: PropertyLocationModel,
                                type: AreaTypeModel | undefined): LocationModule[] | null {
  if (!type) {
    return null;
  }
  const used = location.modules ?? [];
  const allowed = location.allowedModules ?? used;
  const apps = AREA_TAB_MODULES.filter(m => allowed.includes(m) || used.includes(m));
  const differs = apps.some(m => type.modules.includes(m) !== used.includes(m));
  if (!differs) {
    return null;
  }
  return [...used.filter(m => !apps.includes(m)), ...apps.filter(m => type.modules.includes(m) && allowed.includes(m))]
    .sort((a, b) => a - b);
}

/**
 * The property card's "Stalde og områder" (EM-4, EJD-steder B): Skallen's one table of the property's open areas and
 * slurry tanks. Område (the customer's type, with its colour), Betegnelse (the area's name here), Kategori, a box per
 * app (Compliance, Halebid), "afviger" with "Brug standard", and Afslut; "N valgt · Bruges i: + / −" on the ticked
 * rows; "+ Nyt område" (at the top or under an area), "+ Tilføj gyllebeholder" and "Hent gyllebeholdere" above it;
 * "▸ Afsluttede (n)" with Genåbn under it. It replaces the card's "Redigér steder" mode.
 *
 * Every write is an existing endpoint, so the data is what the old places tree and the Miljøtilsyn step 1 tank matrix
 * (E3) write: places through the shared areas, tanks (Åben / Lukket, alarm, Nedlæg with a reason, Genopret) through
 * the Miljøtilsyn tank calls. Nothing is deleted: Afslut and Nedlæg close the area and keep its history (R3). The
 * tank columns show once Miljøtilsyn is published on the tenant, as the tank calls refuse before that. Emits changed
 * after every write that went through, and count with the open areas each time they are read.
 */
@Component({
  selector: 'app-compliance-property-areas-tab',
  imports: [DatePipe, FormsModule, MatTooltip, TranslatePipe],
  providers: [ComplianceAreaTypesService],
  templateUrl: './property-areas-tab.component.html',
})
export class CompliancePropertyAreasTabComponent implements OnChanges {
  private locationsService = inject(ComplianceLocationsService);
  private areaTypesService = inject(ComplianceAreaTypesService);
  private cardService = inject(CompliancePropertyCardService);
  private miljoetilsynService = inject(ComplianceMiljoetilsynService);
  private dialog = inject(MatDialog);
  private translate = inject(TranslateService);
  private router = inject(Router);

  @Input({required: true}) propertyId!: number;
  @Output() changed = new EventEmitter<void>();
  /** The number of open areas, each time they are read: the card's tab count. */
  @Output() count = new EventEmitter<number>();

  readonly kinds = LOCATION_KINDS;
  readonly kindLabels = LOCATION_KIND_LABELS;
  readonly moduleNameKeys = LOCATION_MODULE_NAME_KEYS;
  readonly appModules = AREA_TAB_MODULES;
  readonly reopenBlockKeys = REOPEN_BLOCK_KEYS;
  readonly appCell = appCell;
  readonly setupUrl = PROPERTY_SETUP_URL;
  readonly areaTypesUrl = AREA_TYPES_LINK;

  rows: LocationRow[] = [];
  loaded = false;
  closed: ClosedRow[] = [];
  areaTypes = new Map<number, AreaTypeModel>();
  openTypeGroups: AreaTypeGroup[] = [];
  /** The property's Miljøtilsyn tanks by area id, open and closed. */
  tanks = new Map<number, MiljoetilsynTank>();
  /** Miljøtilsyn is published on the tenant: the tank calls answer. */
  tanksOn = false;

  selected = new Set<number>();
  /** A write is on its way: one runs at a time. */
  saving = false;
  /** Counts the tank reads, so a late answer never overwrites a newer one or a tank write. */
  private tanksRead = 0;
  /** The area whose "Afslut" waits for "Afslut dem først?". */
  closing: LocationRow | null = null;
  error: string | null = null;
  /** A typed create's message: a default module the area did not get. */
  note: string | null = null;
  /** The areas "+ / − ‹modul›" left as they were, with the reason. */
  refused: {name: string; message: string}[] = [];

  /** "+ Nyt område" is open. */
  adding = false;
  newTypeId: number | null = null;
  newKind: PropertyLocationKind = PropertyLocationKind.Stable;
  newParentId: number | null = null;
  newName = '';
  /** The name last suggested from a type: replaced by the next suggestion until the admin types another. */
  private suggestedName: string | null = null;

  /** "Hent gyllebeholdere": the offered names of the old tanks while it is open, with the chosen ones. */
  oldTanks: string[] | null = null;
  chosenOldTanks = new Set<string>();

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['propertyId']) {
      this.selected.clear();
      this.closing = null;
      this.adding = false;
      this.oldTanks = null;
      this.tanksOn = false;
      this.clearMessages();
      this.areaTypesService.list().subscribe({
        next: result => {
          const types = result?.success ? result.model ?? [] : [];
          this.areaTypes = new Map(types.map(t => [t.id, t]));
          this.openTypeGroups = groupByKind(types.filter(t => !t.closedAt));
        },
      });
      // The tank calls refuse until Microting has published Miljøtilsyn; the list says so without a refusal.
      this.miljoetilsynService.properties().subscribe({
        next: result => {
          this.tanksOn = !!(result?.success && result.model?.setPublished);
          this.reloadTanks();
        },
      });
      this.reload();
    }
  }

  /** Reads the open and the closed areas, and the tanks, again; `afterTree` runs once the open ones are read. */
  reload(afterTree?: () => void): void {
    this.locationsService.getTree(this.propertyId).subscribe({
      next: result => {
        if (result?.success) {
          this.rows = flattenLocations(result.model ?? []);
          this.count.emit(this.rows.length);
          const open = new Set(this.rows.map(r => r.location.id));
          this.selected = new Set([...this.selected].filter(id => open.has(id)));
          afterTree?.();
        } else {
          this.showError(result);
        }
        this.loaded = true;
      },
      error: e => {
        this.showError(e);
        this.loaded = true;
      },
    });
    this.cardService.closedAreas(this.propertyId).subscribe({
      next: result => {
        if (result?.success) {
          this.closed = closedRows(result.model ?? []);
        }
      },
    });
    this.reloadTanks();
  }

  private reloadTanks(): void {
    // Only the latest read is kept: an older one, or one sent before a tank write, would bring back what it changed.
    const read = ++this.tanksRead;
    if (!this.tanksOn) {
      this.tanks = new Map();
      return;
    }
    this.miljoetilsynService.setup([this.propertyId]).subscribe({
      next: result => {
        if (read !== this.tanksRead) {
          return;
        }
        const tanks = result?.success ? result.model?.properties?.[0]?.tanks ?? [] : [];
        this.tanks = new Map(tanks.map(t => [t.id, t]));
      },
    });
  }

  /** The lead's links, through the router. */
  go(event: Event, url: string): void {
    event.preventDefault();
    this.router.navigate([url]);
  }

  typeOf(areaTypeId: number | null | undefined): AreaTypeModel | undefined {
    return areaTypeId == null ? undefined : this.areaTypes.get(areaTypeId);
  }

  tankOf(id: number): MiljoetilsynTank | undefined {
    return this.tanks.get(id);
  }

  standardOf(row: LocationRow): LocationModule[] | null {
    return standardModules(row.location, this.typeOf(row.location.areaTypeId));
  }

  /** The live types, plus the area's own type when it is closed (it stays selected, but nowhere else offered). */
  typeGroupsOf(location: PropertyLocationModel): AreaTypeGroup[] {
    const own = this.typeOf(location.areaTypeId);
    return own?.closedAt
      ? groupByKind([...[...this.areaTypes.values()].filter(t => !t.closedAt), own])
      : this.openTypeGroups;
  }

  /** An area used in Compliance or Halebid keeps its kind: a type of another kind is refused by the server. */
  typeLocked(location: PropertyLocationModel, type: AreaTypeModel): boolean {
    return typeChangesUsedKind(location, type);
  }

  // ------------------------------------------------------------------ in-row edits

  /** Område: the area's type, or none. */
  setType(row: LocationRow, target: HTMLSelectElement): void {
    const previous = row.location.areaTypeId ?? null;
    const restore = () => target.value = previous === null ? '' : String(previous);
    const areaTypeId = target.value === '' ? null : Number(target.value);
    this.write(this.areaTypesService.setLocationType(row.location.id, areaTypeId).pipe(requireAnswer()), restore);
  }

  /** Betegnelse: the area's name on this property; a tank's through the tank call, as the tank matrix renames it. */
  rename(row: LocationRow, target: HTMLInputElement): void {
    const location = row.location;
    const name = target.value.trim();
    const restore = () => target.value = location.name;
    if (!name || name === location.name) {
      restore();
      return;
    }
    const tank = this.tankOf(location.id);
    if (tank) {
      this.writeTank(tank, {name}, restore);
      return;
    }
    const model = {parentId: location.parentId, name, sortOrder: location.sortOrder};
    this.write(this.locationsService.update(location.id, model).pipe(requireAnswer()), restore);
  }

  /** An app box: the area's modules with the box's module on or off. */
  toggleModule(row: LocationRow, cell: AppCell, target: HTMLInputElement): void {
    const checked = target.checked;
    const restore = () => target.checked = !checked;
    if (cell.disabled) {
      restore();
      return;
    }
    const modules = (row.location.modules ?? []).filter(m => m !== cell.module);
    if (checked) {
      modules.push(cell.module);
    }
    this.write(this.locationsService.setModules(row.location.id, modules.sort((a, b) => a - b)).pipe(requireAnswer()),
      restore);
  }

  /** "Brug standard": the type's defaults on the app columns. */
  useStandard(row: LocationRow): void {
    const modules = this.standardOf(row);
    if (modules) {
      this.write(this.locationsService.setModules(row.location.id, modules).pipe(requireAnswer()));
    }
  }

  /** Åben / Lukket of a tank, written at once (the tank matrix writes the same through "Næste"). */
  setTankOpen(tank: MiljoetilsynTank, target: HTMLSelectElement): void {
    this.writeTank(tank, {isOpen: target.value === 'open'}, () => target.value = tank.isOpen ? 'open' : 'closed');
  }

  setTankAlarm(tank: MiljoetilsynTank, target: HTMLInputElement): void {
    this.writeTank(tank, {hasAlarm: target.checked}, () => target.checked = tank.hasAlarm);
  }

  /**
   * The tank matrix's update, which takes the whole tank: the change on top of what the table holds. Once through, the
   * table holds the change at once, so the next write builds on it even before the tanks are read again.
   */
  private writeTank(tank: MiljoetilsynTank, change: Partial<Pick<MiljoetilsynTank, 'name' | 'isOpen' | 'hasAlarm'>>,
                    restore: () => void): void {
    const updated = {...tank, ...change};
    this.write(this.miljoetilsynService.updateTank({
      id: tank.id, name: updated.name, isOpen: updated.isOpen, hasAlarm: updated.hasAlarm,
    }).pipe(requireAnswer()), restore, () => {
      this.tanksRead++;
      this.tanks = new Map(this.tanks).set(tank.id, updated);
    });
  }

  // ------------------------------------------------------------------ bulk

  toggleSelected(id: number): void {
    if (!this.selected.delete(id)) {
      this.selected.add(id);
    }
  }

  get allSelected(): boolean {
    return this.rows.length > 0 && this.rows.every(r => this.selected.has(r.location.id));
  }

  toggleAll(): void {
    this.selected = this.allSelected ? new Set() : new Set(this.rows.map(r => r.location.id));
  }

  setModuleOnSelected(module: LocationModule, enabled: boolean): void {
    if (this.saving || !this.selected.size) {
      return;
    }
    const names = new Map(this.rows.map(r => [r.location.id, r.location.name]));
    const model = {locationIds: [...this.selected], module, enabled};
    const call = this.locationsService.setModuleOnMany(this.propertyId, model).pipe(requireAnswer());
    this.write(call, undefined, result => {
      this.refused = (result.model?.refused ?? [])
        .map(r => ({name: names.get(r.locationId) ?? String(r.locationId), message: r.message}));
    });
  }

  // ------------------------------------------------------------------ add

  startAdd(): void {
    this.clearMessages();
    this.oldTanks = null;
    this.adding = true;
    this.newTypeId = null;
    this.newKind = PropertyLocationKind.Stable;
    this.newParentId = null;
    this.newName = '';
    this.suggestedName = null;
  }

  get newType(): AreaTypeModel | undefined {
    return this.typeOf(this.newTypeId);
  }

  /** A type gives the new area its kind and a suggested Betegnelse ("Farestald 2"). */
  chooseNewType(value: string): void {
    this.newTypeId = value === '' ? null : Number(value);
    this.suggest();
  }

  chooseNewParent(value: string): void {
    this.newParentId = value === '' ? null : Number(value);
    this.suggest();
  }

  /** The suggestion replaces the name while that is empty or still the last suggestion. */
  private suggest(): void {
    const type = this.newType;
    if (!type) {
      return;
    }
    this.newKind = type.kind;
    const suggestion = nameWithDesignation(type.name,
      suggestDesignation(type, this.rows.map(r => r.location), this.newParentId));
    if (!this.newName.trim() || this.newName === this.suggestedName) {
      this.newName = suggestion;
    }
    this.suggestedName = suggestion;
  }

  submitAdd(): void {
    const name = this.newName.trim();
    if (!name || this.saving) {
      return;
    }
    const type = this.newType;
    const body: PropertyLocationCreateModel = {parentId: this.newParentId, kind: Number(this.newKind), name};
    if (type) {
      body.areaTypeId = type.id;
    }
    this.write(this.locationsService.create(this.propertyId, body).pipe(requireAnswer()), undefined, result => {
      this.adding = false;
      // A typed create names the defaults the area did not get.
      this.note = type ? result.message || null : null;
    });
  }

  // ------------------------------------------------------------------ tanks

  /** "+ Tilføj gyllebeholder": the tank matrix's "+ Tilføj beholder", an open tank without alarm. */
  addTank(): void {
    const taken = [...this.tanks.values()].map(t => t.name)
      .concat(this.rows.filter(r => r.location.parentId === null).map(r => r.location.name))
      .concat(this.closed.filter(r => r.area.parentId === null).map(r => r.area.name));
    const name = nextTankName(taken, this.translate.instant('Compliance miljoetilsyn: Slurry tank'));
    this.clearMessages();
    this.write(this.miljoetilsynService.createTank(this.propertyId, {name, isOpen: true, hasAlarm: false})
      .pipe(requireAnswer()));
  }

  /** "Hent gyllebeholdere": the old "03. Flydelag" tanks that are no outdoor area yet. */
  openOldTanks(): void {
    this.clearMessages();
    this.adding = false;
    this.chosenOldTanks = new Set();
    this.locationsService.getTankNames(this.propertyId).pipe(requireSuccess()).subscribe({
      next: result => this.oldTanks = result.model ?? [],
      error: e => this.showError(e),
    });
  }

  toggleOldTank(name: string): void {
    if (!this.chosenOldTanks.delete(name)) {
      this.chosenOldTanks.add(name);
    }
  }

  importOldTanks(): void {
    const names = (this.oldTanks ?? []).filter(name => this.chosenOldTanks.has(name));
    if (names.length) {
      this.write(this.locationsService.importTanks(this.propertyId, names).pipe(requireAnswer()), undefined,
        () => this.oldTanks = null);
    }
  }

  // ------------------------------------------------------------------ afslut / genåbn

  /**
   * "Afslut": a tank asks "Nedlæg?" with an optional reason (the tank matrix's dialog), which closes it and its
   * controls; another area with live controls on it or below asks "Afslut dem først?" first.
   */
  askClose(row: LocationRow): void {
    this.clearMessages();
    const tank = this.tankOf(row.location.id);
    if (tank) {
      this.dialog.open<ComplianceTankCloseDialogComponent, TankCloseDialogData, TankCloseDialogResult>(
        ComplianceTankCloseDialogComponent, {data: {name: tank.name}, minWidth: 420, maxWidth: '95vw'})
        .afterClosed().subscribe(answer => {
          if (answer) {
            this.write(this.miljoetilsynService.closeTank(tank.id, answer.reason).pipe(requireAnswer()));
          }
        });
      return;
    }
    if (row.subtreeControls > 0) {
      this.closing = row;
      return;
    }
    this.close(row, false);
  }

  confirmClose(): void {
    const row = this.closing;
    this.closing = null;
    if (row) {
      this.close(row, true);
    }
  }

  private close(row: LocationRow, closeControls: boolean): void {
    if (this.saving) {
      return;
    }
    this.saving = true;
    this.cardService.close(row.location.id, closeControls)
      .pipe(requireSuccess(), finalize(() => this.saving = false))
      .subscribe({
        next: () => this.afterWrite(),
        error: e => {
          if (closeControls) {
            this.onWriteError(e);
            return;
          }
          // The host completes a 409 without its status, so read the tree again: live controls now on the area or
          // below it ask "Afslut dem først?"; any other refusal is shown as it is.
          this.reload(() => {
            const now = this.rows.find(r => r.location.id === row.location.id);
            if (now && now.subtreeControls > 0) {
              this.closing = now;
            } else {
              this.showError(e);
            }
          });
        },
      });
  }

  /** "Genåbn"; a tank's is the tank matrix's Genopret, which also clears its reason. */
  reopen(area: PropertyCardClosedAreaModel): void {
    if (area.reopenBlockedBy) {
      return;
    }
    this.clearMessages();
    const call = this.tankOf(area.id)
      ? this.miljoetilsynService.reopenTank(area.id)
      : this.cardService.reopen(area.id);
    this.write(call.pipe(requireAnswer()));
  }

  // ------------------------------------------------------------------ writes

  /**
   * One write at a time. Through, the areas are read again and the card hears it; refused or failed, the control is
   * put back (`restore`), the reason shown and the areas read again, as they may have changed.
   */
  private write<T extends {success: boolean; message?: string}>(call: Observable<T>, restore?: () => void,
                                                                done?: (result: T) => void): void {
    if (this.saving) {
      restore?.();
      return;
    }
    this.clearMessages();
    this.saving = true;
    call.pipe(finalize(() => this.saving = false)).subscribe({
      next: result => {
        if (result?.success) {
          done?.(result);
          this.afterWrite();
        } else {
          restore?.();
          this.onWriteError(result);
        }
      },
      error: e => {
        restore?.();
        this.onWriteError(e);
      },
    });
  }

  private afterWrite(): void {
    this.reload();
    this.changed.emit();
  }

  private onWriteError(error: unknown): void {
    this.showError(error);
    this.reload();
  }

  private showError(error: unknown): void {
    this.error = complianceErrorText(error);
  }

  private clearMessages(): void {
    this.error = null;
    this.note = null;
    this.refused = [];
  }
}
