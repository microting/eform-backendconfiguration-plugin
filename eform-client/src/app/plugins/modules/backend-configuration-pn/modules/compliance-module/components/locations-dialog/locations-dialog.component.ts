import {Component, OnInit, inject} from '@angular/core';
import {HttpErrorResponse} from '@angular/common/http';
import {FormsModule} from '@angular/forms';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {MatIconButton} from '@angular/material/button';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslatePipe} from '@ngx-translate/core';
import {finalize} from 'rxjs';
import {LOCATION_MODULE_NAME_KEYS} from '../../../tail-bite/shared/tail-bite-tree';
import {LocationModule, PropertyLocationKind, PropertyLocationModel} from '../../models/compliance-locations.models';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {requireAnswer} from '../../services/compliance-errors';
import {COMPLIANCE_GENERIC_ERROR, complianceErrorMessage} from '../../services/compliance-templates.service';

export interface LocationsDialogData {
  propertyId: number;
}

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

/**
 * "Områder": the property's shared places ("Stald", "Rum", "Udendørs", nested freely). "+ Nyt sted" adds one at the
 * top or below a place; a place with live controls (on it or below it) asks "Luk kontrollerne på stedet?" and is then
 * deleted with its controls closed, never deleted. "Hent gyllebeholdere" offers the property's slurry tanks as
 * outdoor places. Closes with true when anything changed, so the tab reloads.
 */
@Component({
  selector: 'app-compliance-locations-dialog',
  imports: [
    FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, MatIcon, MatIconButton, MatTooltip, TranslatePipe,
  ],
  templateUrl: './locations-dialog.component.html',
})
export class ComplianceLocationsDialogComponent implements OnInit {
  private service = inject(ComplianceLocationsService);
  private dialogRef = inject<MatDialogRef<ComplianceLocationsDialogComponent, boolean>>(MatDialogRef);
  private data = inject<LocationsDialogData>(MAT_DIALOG_DATA);

  readonly kinds = [PropertyLocationKind.Stable, PropertyLocationKind.Room, PropertyLocationKind.Outdoor];
  readonly kindLabels = LOCATION_KIND_LABELS;

  rows: LocationRow[] = [];
  loaded = false;
  changed = false;
  error: string | null = null;
  /** A "Bruges i" change is on its way: one request runs at a time. */
  savingModules = false;

  /** The open "+ Nyt sted" form: undefined when closed, null for the top of the tree. */
  addingUnder: number | null | undefined = undefined;
  newKind: PropertyLocationKind = PropertyLocationKind.Stable;
  newName = '';

  editingId: number | null = null;
  editName = '';

  /** The place whose delete waits for "Luk kontrollerne på stedet?". */
  closing: PropertyLocationModel | null = null;

  /** The offered tank names while "Hent gyllebeholdere" is open, with the chosen ones. */
  tanks: string[] | null = null;
  chosenTanks = new Set<string>();

  ngOnInit(): void {
    this.reload();
  }

  reload(): void {
    this.service.getTree(this.data.propertyId).subscribe({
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
    this.error = null;
    this.savingModules = true;
    this.service.setModules(location.id, modules).pipe(requireAnswer(), finalize(() => this.savingModules = false))
      .subscribe({
        next: result => {
          if (result?.success) {
            this.changed = true;
          } else {
            restore();
            this.showError(result);
          }
          this.reload();
        },
        error: e => {
          restore();
          this.showError(e);
          this.reload();
        },
      });
  }

  // ------------------------------------------------------------------ add

  startAdd(parentId: number | null): void {
    this.error = null;
    this.addingUnder = parentId;
    this.newName = '';
    const parent = this.rows.find(r => r.location.id === parentId)?.location;
    this.newKind = parent ? parent.kind : PropertyLocationKind.Stable;
  }

  cancelAdd(): void {
    this.addingUnder = undefined;
  }

  submitAdd(): void {
    const name = this.newName.trim();
    if (!name || this.addingUnder === undefined) {
      return;
    }
    this.service.create(this.data.propertyId, {parentId: this.addingUnder, kind: Number(this.newKind), name})
      .pipe(requireAnswer()).subscribe({
        next: result => this.afterWrite(result, () => this.addingUnder = undefined),
        error: e => this.showError(e),
      });
  }

  // ------------------------------------------------------------------ rename

  startEdit(location: PropertyLocationModel): void {
    this.error = null;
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
    this.error = null;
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
    this.error = null;
    this.chosenTanks = new Set();
    this.service.getTankNames(this.data.propertyId).subscribe({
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
    this.service.importTanks(this.data.propertyId, names).subscribe({
      next: result => this.afterWrite(result, () => this.tanks = null),
      error: e => this.showError(e),
    });
  }

  close(): void {
    this.dialogRef.close(this.changed);
  }

  private afterWrite(result: {success: boolean; message?: string} | null, done?: () => void): void {
    if (!result?.success) {
      // A refusal (an open outbreak, a changed area) shows its reason; the tree is reloaded, it may have changed.
      this.showError(result);
    } else {
      this.changed = true;
      done?.();
    }
    this.reload();
  }

  private showError(error: unknown): void {
    this.error = complianceErrorMessage(error) ?? COMPLIANCE_GENERIC_ERROR;
  }
}
