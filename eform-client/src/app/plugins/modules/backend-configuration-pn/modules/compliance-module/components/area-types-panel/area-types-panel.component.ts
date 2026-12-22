import {Component, OnInit, inject} from '@angular/core';
import {NgTemplateOutlet} from '@angular/common';
import {FormsModule} from '@angular/forms';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, finalize} from 'rxjs';
import {OperationResult} from 'src/app/common/models';
import {LOCATION_MODULE_NAME_KEYS} from '../../../tail-bite/shared/tail-bite-tree';
import {
  AREA_TYPE_DEFAULT_MODULES,
  AREA_TYPE_PALETTE,
  AreaTypeModel,
  AreaTypeUpdateModel,
} from '../../models/compliance-area-types.models';
import {LocationModule, PropertyLocationKind} from '../../models/compliance-locations.models';
import {ComplianceAreaTypesService} from '../../services/compliance-area-types.service';
import {requireAnswer} from '../../services/compliance-errors';
import {COMPLIANCE_GENERIC_ERROR, complianceErrorMessage} from '../../services/compliance-templates.service';
import {LOCATION_KIND_LABELS} from '../locations-tree/locations-tree.component';

/** The kinds of type, in the order the panel shows them. */
const KINDS = [PropertyLocationKind.Stable, PropertyLocationKind.Room, PropertyLocationKind.Outdoor];

/** One category of the panel: its live types and the modules a type of it can default to. */
export interface AreaTypeSection {
  kind: PropertyLocationKind;
  modules: LocationModule[];
  /** Only a stable type carries an eBoard colour. */
  hasColor: boolean;
  types: AreaTypeModel[];
}

/** What a change does after its answer: `restore` puts its control back on a refusal, `done` runs on success. */
interface RunHooks {
  restore?: () => void;
  done?: () => void;
}

function byOrder(a: AreaTypeModel, b: AreaTypeModel): number {
  return a.sortOrder - b.sortOrder || a.name.localeCompare(b.name);
}

/**
 * "Typer (hele kunden)": the customer's area types by category (Stald, Rum, Udendørs). A type is renamed inline, its
 * default modules ("Standard for nye") ticked, a stable type given an eBoard colour, closed ("Afslut") and reopened
 * ("Genåbn"), and deleted ("Slet") while no property uses it. Every change goes to the server and the list is read
 * again; one request runs at a time, and a refusal is shown as the server words it.
 */
@Component({
  selector: 'app-compliance-area-types-panel',
  imports: [FormsModule, NgTemplateOutlet, TranslatePipe],
  templateUrl: './area-types-panel.component.html',
})
export class ComplianceAreaTypesPanelComponent implements OnInit {
  private service = inject(ComplianceAreaTypesService);

  readonly palette = AREA_TYPE_PALETTE;
  readonly kindLabels = LOCATION_KIND_LABELS;
  readonly moduleNameKeys = LOCATION_MODULE_NAME_KEYS;

  sections: AreaTypeSection[] = KINDS.map(kind => ({
    kind, modules: AREA_TYPE_DEFAULT_MODULES[kind], hasColor: kind === PropertyLocationKind.Stable, types: [],
  }));
  closed: AreaTypeModel[] = [];
  showClosed = false;
  /** The add row's name, per kind. */
  newNames: Record<number, string> = Object.fromEntries(KINDS.map(kind => [kind, '']));
  /** A change is on its way (until the list is read again): one request runs at a time. */
  busy = false;
  error: string | null = null;

  ngOnInit(): void {
    this.reload();
  }

  reload(): void {
    this.service.list().pipe(requireAnswer(), finalize(() => this.busy = false)).subscribe({
      next: result => {
        if (!result?.success) {
          this.showError(result);
          return;
        }
        const types = result.model ?? [];
        this.sections = this.sections.map(section => ({
          ...section,
          types: types.filter(t => t.kind === section.kind && !t.closedAt).sort(byOrder),
        }));
        this.closed = types.filter(t => !!t.closedAt).sort((a, b) => a.kind - b.kind || byOrder(a, b));
      },
      error: e => this.showError(e),
    });
  }

  // ------------------------------------------------------------------ changes

  rename(type: AreaTypeModel, input: HTMLInputElement): void {
    const name = input.value.trim();
    const restore = () => input.value = type.name;
    if (!name || name === type.name) {
      restore();
      return;
    }
    this.update(type, {name}, {restore});
  }

  toggleModule(type: AreaTypeModel, module: LocationModule, target: HTMLInputElement): void {
    const modules = type.modules.filter(m => m !== module);
    if (target.checked) {
      modules.push(module);
    }
    this.update(type, {modules: modules.sort((a, b) => a - b)}, {restore: () => target.checked = !target.checked});
  }

  setColor(type: AreaTypeModel, color: string | null): void {
    if (color !== type.color) {
      this.update(type, {color});
    }
  }

  add(kind: PropertyLocationKind): void {
    const name = this.newNames[kind].trim();
    if (!name) {
      return;
    }
    // A new type starts in Compliance only and without a colour; both are set on its row.
    this.run(this.service.create({name, kind, color: null, modules: [LocationModule.Compliance]}),
      {done: () => this.newNames[kind] = ''});
  }

  close(type: AreaTypeModel): void {
    this.run(this.service.close(type.id));
  }

  reopen(type: AreaTypeModel): void {
    this.run(this.service.reopen(type.id));
  }

  delete(type: AreaTypeModel): void {
    this.run(this.service.delete(type.id));
  }

  /** The whole type with one change: the API replaces name, colour, modules and sortOrder together. */
  private update(type: AreaTypeModel, change: Partial<AreaTypeUpdateModel>, hooks: RunHooks = {}): void {
    const model: AreaTypeUpdateModel = {
      name: type.name, color: type.color, modules: type.modules, sortOrder: type.sortOrder, ...change,
    };
    this.run(this.service.update(type.id, model), hooks);
  }

  /** Sends one change, then reads the list again; a refused or failed change is put back and its reason shown. */
  private run(request: Observable<OperationResult>, {restore, done}: RunHooks = {}): void {
    if (this.busy) {
      restore?.();
      return;
    }
    this.busy = true;
    this.error = null;
    request.pipe(requireAnswer()).subscribe({
      next: result => {
        if (result?.success) {
          done?.();
        } else {
          restore?.();
          this.showError(result);
        }
        this.reload();
      },
      error: e => {
        restore?.();
        this.showError(e);
        this.reload();
      },
    });
  }

  private showError(error: unknown): void {
    this.error = complianceErrorMessage(error) ?? COMPLIANCE_GENERIC_ERROR;
  }
}
