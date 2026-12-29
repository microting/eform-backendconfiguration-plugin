import {Component, EventEmitter, Input, OnChanges, Output, SimpleChanges, inject} from '@angular/core';
import {HttpErrorResponse} from '@angular/common/http';
import {FormsModule} from '@angular/forms';
import {MatIconButton} from '@angular/material/button';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslatePipe} from '@ngx-translate/core';
import {finalize} from 'rxjs';
import {LOCATION_MODULE_NAME_KEYS} from '../../../tail-bite/shared/tail-bite-tree';
import {AreaTypeModel} from '../../models/compliance-area-types.models';
import {
  LocationModule,
  PropertyLocationCreateModel,
  PropertyLocationKind,
  PropertyLocationModel,
} from '../../models/compliance-locations.models';
import {ComplianceAreaTypesService} from '../../services/compliance-area-types.service';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {requireAnswer} from '../../services/compliance-errors';
import {COMPLIANCE_GENERIC_ERROR, complianceErrorMessage} from '../../services/compliance-templates.service';
import {nameWithDesignation, suggestDesignation} from './area-name-suggestion';

/** The kinds of area, in the order the tree's selects list them. */
export const LOCATION_KINDS = [PropertyLocationKind.Stable, PropertyLocationKind.Room, PropertyLocationKind.Outdoor];

export const LOCATION_KIND_LABELS: Record<PropertyLocationKind, string> = {
  [PropertyLocationKind.Stable]: 'Compliance module: Stable',
  [PropertyLocationKind.Room]: 'Compliance module: Room',
  [PropertyLocationKind.Outdoor]: 'Compliance module: Outdoor',
};

export interface LocationRow {
  location: PropertyLocationModel;
  depth: number;
  /** Live controls on the place or on any place below it. */
  subtreeControls: number;
}

export interface ModuleBox {
  module: LocationModule;
  nameKey: string;
  checked: boolean;
  disabled: boolean;
}

/** "Bruges i": a box per module in allowedModules ∪ modules, in enum order. Unknown modules are not shown. */
export function moduleBoxes(location: PropertyLocationModel): ModuleBox[] {
  const allowed = location.allowedModules ?? [];
  const used = location.modules ?? [];
  return [...new Set([...allowed, ...used])]
    .filter(module => !!LOCATION_MODULE_NAME_KEYS[module])
    .sort((a, b) => a - b)
    .map(module => ({
      module, nameKey: LOCATION_MODULE_NAME_KEYS[module], checked: used.includes(module),
      // The only ticked module cannot be removed (the server refuses it): the box is dead, so it is disabled.
      disabled: !allowed.includes(module) || (used.length === 1 && used[0] === module),
    }));
}

/** The tree depth first, as it is shown: each place followed by the places below it. */
export function flattenLocations(locations: PropertyLocationModel[], depth = 0): LocationRow[] {
  return locations.flatMap(location => {
    const below = flattenLocations(location.children ?? [], depth + 1);
    const subtreeControls = location.liveControlCount
      + below.filter(r => r.depth === depth + 1).reduce((sum, r) => sum + r.subtreeControls, 0);
    return [{location, depth, subtreeControls}, ...below];
  });
}

/** The types a select offers under one kind label. */
export interface AreaTypeGroup {
  kind: PropertyLocationKind;
  types: AreaTypeModel[];
}

/**
 * An area used in Compliance or Halebid keeps its kind: a type of another kind would change it, so the server refuses
 * it.
 */
export function typeChangesUsedKind(location: PropertyLocationModel, type: AreaTypeModel): boolean {
  const modules = location.modules ?? [];
  return type.kind !== location.kind
    && [LocationModule.Compliance, LocationModule.TailBite].some(m => modules.includes(m));
}

/** The types grouped by kind, in kind order and then sortOrder; kinds without a type are left out. */
export function groupByKind(types: AreaTypeModel[]): AreaTypeGroup[] {
  return LOCATION_KINDS
    .map(kind => ({
      kind,
      types: types.filter(t => t.kind === kind).sort((a, b) => a.sortOrder - b.sortOrder || a.name.localeCompare(b.name)),
    }))
    .filter(group => group.types.length > 0);
}

/**
 * "Områder": the property's shared places ("Stald", "Rum", "Udendørs", nested freely). "+ Nyt sted" adds one at the
 * top or below a place; a place with live controls (on it or below it) asks "Luk kontrollerne på stedet?" and is then
 * deleted with its controls closed, never deleted. "Hent gyllebeholdere" offers the property's slurry tanks as
 * outdoor places. Emits changed after every write that went through, so the host reloads.
 *
 * Where the host provides ComplianceAreaTypesService, the customer's area types show too: a Type column that sets an
 * area's type, and a type in "+ Nyt sted" that gives the new area its kind, a suggested name and default modules.
 */
@Component({
  selector: 'app-compliance-locations-tree',
  imports: [FormsModule, MatIcon, MatIconButton, MatTooltip, TranslatePipe],
  templateUrl: './locations-tree.component.html',
})
export class ComplianceLocationsTreeComponent implements OnChanges {
  private service = inject(ComplianceLocationsService);
  private areaTypesService = inject(ComplianceAreaTypesService, {optional: true});

  @Input({required: true}) propertyId!: number;
  @Output() changed = new EventEmitter<void>();

  readonly kinds = LOCATION_KINDS;
  readonly kindLabels = LOCATION_KIND_LABELS;
  readonly moduleNameKeys = LOCATION_MODULE_NAME_KEYS;
  /** Types are shown exactly when the host provides the types service. */
  readonly typesOn = this.areaTypesService !== null;

  /** The customer's types, live and closed. */
  areaTypes: AreaTypeModel[] = [];
  /** The live types, grouped by kind: what can be chosen. */
  openTypeGroups: AreaTypeGroup[] = [];
  /** A Type change is on its way: one request runs at a time. */
  savingType = false;
  /** A successful typed create's message: a default module the area did not get. */
  note: string | null = null;

  rows: LocationRow[] = [];
  loaded = false;
  error: string | null = null;
  /** A "Bruges i" change is on its way: one request runs at a time. */
  savingModules = false;

  /** The open "+ Nyt sted" form: undefined when closed, null for the top of the tree. */
  addingUnder: number | null | undefined = undefined;
  newKind: PropertyLocationKind = PropertyLocationKind.Stable;
  newName = '';
  /** The type of the new area; null for none. */
  newTypeId: number | null = null;
  /** "Betegnelse": with a type, what follows its name in the suggested name ("2" in "Farestald 2"). */
  newDesignation = '';
  /** The name last suggested from a type: replaced by the next suggestion until the admin types another. */
  private suggestedName: string | null = null;
  /** The ticked default modules of the chosen type. */
  newModules = new Set<LocationModule>();

  editingId: number | null = null;
  editName = '';

  /** The place whose delete waits for "Luk kontrollerne på stedet?". */
  closing: PropertyLocationModel | null = null;

  /** The offered tank names while "Hent gyllebeholdere" is open, with the chosen ones. */
  tanks: string[] | null = null;
  chosenTanks = new Set<string>();

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['propertyId']) {
      // Another property: an open form, question or message belongs to the one before.
      this.addingUnder = undefined;
      this.editingId = null;
      this.closing = null;
      this.tanks = null;
      this.clearMessages();
      this.reload();
    }
  }

  reload(): void {
    this.service.getTree(this.propertyId).subscribe({
      next: result => {
        if (result?.success) {
          this.rows = flattenLocations(result.model ?? []);
        } else {
          this.showError(result);
        }
        this.loaded = true;
      },
      error: e => this.showError(e),
    });
    this.areaTypesService?.list().subscribe({
      next: result => {
        if (result?.success) {
          this.areaTypes = result.model ?? [];
          this.openTypeGroups = groupByKind(this.areaTypes.filter(t => !t.closedAt));
        } else {
          this.showTypesError(result);
        }
      },
      error: e => this.showTypesError(e),
    });
  }

  nameOf(id: number | null): string {
    return this.rows.find(r => r.location.id === id)?.location.name ?? '';
  }

  // ------------------------------------------------------------------ bruges i

  readonly boxesOf = moduleBoxes;

  toggleModule(location: PropertyLocationModel, box: ModuleBox, target: HTMLInputElement): void {
    const checked = target.checked;
    if (this.savingModules || box.disabled) {
      target.checked = !checked;
      return;
    }
    /** A refused or failed change leaves the box as it was. */
    const restore = () => target.checked = !checked;
    const modules = (location.modules ?? []).filter(m => m !== box.module);
    if (checked) {
      modules.push(box.module);
    }
    modules.sort((a, b) => a - b);
    this.clearMessages();
    this.savingModules = true;
    this.service.setModules(location.id, modules).pipe(requireAnswer(), finalize(() => this.savingModules = false))
      .subscribe(this.inPlaceWrite(restore));
  }

  /**
   * A change made in place (a "Bruges i" box, a Type select): through, it tells the host; refused or failed, the
   * control is put back and the reason shown. The tree is reloaded either way, it may have changed.
   */
  private inPlaceWrite(restore: () => void) {
    return {
      next: (result: {success: boolean; message?: string} | null) => {
        if (result?.success) {
          this.changed.emit();
        } else {
          restore();
          this.showError(result);
        }
        this.reload();
      },
      error: (e: unknown) => {
        restore();
        this.showError(e);
        this.reload();
      },
    };
  }

  // ------------------------------------------------------------------ type

  /** The live types, plus the area's own type when it is closed (it stays selected, but nowhere else offered). */
  typeGroupsOf(location: PropertyLocationModel): AreaTypeGroup[] {
    const own = this.areaTypes.find(t => t.id === location.areaTypeId);
    return own?.closedAt ? groupByKind([...this.areaTypes.filter(t => !t.closedAt), own]) : this.openTypeGroups;
  }

  /** An area used in Compliance or Halebid keeps its kind: a type of another kind would change it, so the server refuses it. */
  typeLocked(location: PropertyLocationModel, type: AreaTypeModel): boolean {
    return typeChangesUsedKind(location, type);
  }

  setType(location: PropertyLocationModel, target: HTMLSelectElement): void {
    const previous = location.areaTypeId ?? null;
    /** A refused or failed change puts the select back as it was. */
    const restore = () => target.value = previous === null ? '' : String(previous);
    if (this.savingType || !this.areaTypesService) {
      restore();
      return;
    }
    const areaTypeId = target.value === '' ? null : Number(target.value);
    this.clearMessages();
    this.savingType = true;
    this.areaTypesService.setLocationType(location.id, areaTypeId)
      .pipe(requireAnswer(), finalize(() => this.savingType = false))
      .subscribe(this.inPlaceWrite(restore));
  }

  // ------------------------------------------------------------------ add

  startAdd(parentId: number | null): void {
    this.clearMessages();
    this.addingUnder = parentId;
    this.newName = '';
    this.newTypeId = null;
    this.newDesignation = '';
    this.suggestedName = null;
    this.newModules = new Set();
    const parent = this.rows.find(r => r.location.id === parentId)?.location;
    this.newKind = parent ? parent.kind : PropertyLocationKind.Stable;
  }

  get newType(): AreaTypeModel | undefined {
    return this.areaTypes.find(t => t.id === this.newTypeId);
  }

  chooseNewType(value: string): void {
    this.newTypeId = value === '' ? null : Number(value);
    const type = this.newType;
    this.newModules = new Set(type?.modules ?? []);
    // "Uden type" keeps the last suggestion: a name still equal to it is replaced by the next type's.
    if (!type || this.addingUnder === undefined) {
      return;
    }
    this.newKind = type.kind;
    this.newDesignation = suggestDesignation(type, this.rows.map(r => r.location), this.addingUnder);
    this.suggest(type);
  }

  /** A changed "Betegnelse" gives the name "<type> <betegnelse>", unless the admin typed a name of their own. */
  changeDesignation(designation: string): void {
    this.newDesignation = designation;
    const type = this.newType;
    if (type) {
      this.suggest(type);
    }
  }

  /** The type's name with the designation; it replaces the name while that is empty or still the last suggestion. */
  private suggest(type: AreaTypeModel): void {
    const suggestion = nameWithDesignation(type.name, this.newDesignation);
    if (!this.newName.trim() || this.newName === this.suggestedName) {
      this.newName = suggestion;
    }
    this.suggestedName = suggestion;
  }

  /** A name, and with a type that offers modules at least one ticked: the server refuses an empty list. */
  get canSubmitAdd(): boolean {
    const type = this.newType;
    return !!this.newName.trim() && (!type?.modules.length || type.modules.some(m => this.newModules.has(m)));
  }

  toggleNewModule(module: LocationModule): void {
    if (!this.newModules.delete(module)) {
      this.newModules.add(module);
    }
  }

  cancelAdd(): void {
    this.addingUnder = undefined;
  }

  submitAdd(): void {
    const name = this.newName.trim();
    if (!this.canSubmitAdd || this.addingUnder === undefined) {
      return;
    }
    const type = this.newType;
    const body: PropertyLocationCreateModel = {parentId: this.addingUnder, kind: Number(this.newKind), name};
    if (type) {
      body.areaTypeId = type.id;
      const modules = type.modules.filter(m => this.newModules.has(m));
      if (modules.length !== type.modules.length) {
        body.modules = modules;
      }
    }
    this.note = null;
    this.service.create(this.propertyId, body).pipe(requireAnswer()).subscribe({
      next: result => this.afterWrite(result, () => {
        this.addingUnder = undefined;
        // A typed create names the defaults the area did not get; an untyped one has nothing to say.
        this.note = type ? result.message || null : null;
      }),
      error: e => this.showError(e),
    });
  }

  // ------------------------------------------------------------------ rename

  startEdit(location: PropertyLocationModel): void {
    this.clearMessages();
    this.editingId = location.id;
    this.editName = location.name;
  }

  submitEdit(location: PropertyLocationModel): void {
    const name = this.editName.trim();
    if (!name) {
      return;
    }
    this.service.update(location.id, {parentId: location.parentId, name, sortOrder: location.sortOrder})
      .pipe(requireAnswer()).subscribe({
        next: result => this.afterWrite(result, () => this.editingId = null),
        error: e => this.showError(e),
      });
  }

  // ------------------------------------------------------------------ delete

  askDelete(row: LocationRow): void {
    this.clearMessages();
    if (row.subtreeControls > 0) {
      this.closing = row.location;
      return;
    }
    this.delete(row.location, false);
  }

  confirmClose(): void {
    const location = this.closing;
    this.closing = null;
    if (location) {
      this.delete(location, true);
    }
  }

  private delete(location: PropertyLocationModel, closeControls: boolean): void {
    this.service.delete(location.id, closeControls).pipe(requireAnswer()).subscribe({
      next: result => this.afterWrite(result),
      error: e => {
        // Controls the tree did not show yet: the server asks the same question.
        if (!closeControls && e instanceof HttpErrorResponse && e.status === 409) {
          this.closing = location;
          return;
        }
        this.showError(e);
      },
    });
  }

  // ------------------------------------------------------------------ slurry tanks

  openTanks(): void {
    this.clearMessages();
    this.chosenTanks = new Set();
    this.service.getTankNames(this.propertyId).subscribe({
      next: result => result?.success ? this.tanks = result.model ?? [] : this.showError(result),
      error: e => this.showError(e),
    });
  }

  toggleTank(name: string): void {
    if (!this.chosenTanks.delete(name)) {
      this.chosenTanks.add(name);
    }
  }

  importTanks(): void {
    const names = (this.tanks ?? []).filter(name => this.chosenTanks.has(name));
    if (!names.length) {
      return;
    }
    this.service.importTanks(this.propertyId, names).subscribe({
      next: result => this.afterWrite(result, () => this.tanks = null),
      error: e => this.showError(e),
    });
  }

  private afterWrite(result: {success: boolean; message?: string} | null, done?: () => void): void {
    if (!result?.success) {
      // A refusal (an open outbreak, a changed area) shows its reason; the tree is reloaded, it may have changed.
      this.showError(result);
    } else {
      this.changed.emit();
      done?.();
    }
    this.reload();
  }

  private showError(error: unknown): void {
    this.error = complianceErrorMessage(error) ?? COMPLIANCE_GENERIC_ERROR;
  }

  /** The type list loads beside the tree: the tree's error, the more important one, is never replaced by it. */
  private showTypesError(error: unknown): void {
    this.error ??= complianceErrorMessage(error) ?? COMPLIANCE_GENERIC_ERROR;
  }

  /** A new action starts without the last one's error or note. */
  private clearMessages(): void {
    this.error = null;
    this.note = null;
  }
}
