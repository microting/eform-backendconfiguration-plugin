import {Component, DestroyRef, OnInit, inject, signal} from '@angular/core';
import {DatePipe} from '@angular/common';
import {FormsModule} from '@angular/forms';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {Observable, finalize} from 'rxjs';
import {OperationResult} from 'src/app/common/models';
import {LOCATION_MODULE_NAME_KEYS} from '../../../tail-bite/shared/tail-bite-tree';
import {
  AREA_TYPE_DEFAULT_MODULES,
  AREA_TYPE_PALETTE,
  AreaTypeModel,
  AreaTypeUpdateModel,
  AreaTypeUsageModel,
  newTypeColor,
  newTypeDefaults,
} from '../../models/compliance-area-types.models';
import {LocationModule, PropertyLocationKind} from '../../models/compliance-locations.models';
import {ComplianceAreaTypesService} from '../../services/compliance-area-types.service';
import {requireAnswer} from '../../services/compliance-errors';
import {COMPLIANCE_GENERIC_ERROR, complianceErrorMessage} from '../../services/compliance-templates.service';

/** How long "Gemt – slår igennem alle steder" stays under a renamed type (Skallen: 2 s). */
export const AREA_TYPE_SAVED_MS = 2000;

/** The kinds of type, in the order the panel shows them. */
const KINDS = [PropertyLocationKind.Stable, PropertyLocationKind.Room, PropertyLocationKind.Outdoor];

/** Every module a type may carry, one column each in every section; a kind that cannot carry one shows "–". */
const MODULE_COLUMNS = [...new Set(KINDS.flatMap(kind => AREA_TYPE_DEFAULT_MODULES[kind]))].sort((a, b) => a - b);

/** The header icons, as on the worker functions (Opsætning medarbejdere). */
const MODULE_ICONS: Readonly<Partial<Record<LocationModule, string>>> = {
  [LocationModule.Compliance]: 'fact_check',
  [LocationModule.TailBite]: 'pets',
};

/** A section's plural heading (Stalde, Rum, Udendørs), its empty-row text and its add row's placeholder. */
const SECTION_LABELS: Readonly<Record<PropertyLocationKind, {heading: string; empty: string; placeholder: string}>> = {
  [PropertyLocationKind.Stable]: {
    heading: 'Compliance module: Stables', empty: 'Compliance module: No stables yet.',
    placeholder: 'Compliance module: New name, e.g. Kalvehytte',
  },
  [PropertyLocationKind.Room]: {
    heading: 'Compliance module: Rooms', empty: 'Compliance module: No rooms yet.',
    placeholder: 'Compliance module: New name, e.g. Værksted',
  },
  [PropertyLocationKind.Outdoor]: {
    heading: 'Compliance module: Outdoor areas', empty: 'Compliance module: No outdoor areas yet.',
    placeholder: 'Compliance module: New name, e.g. Plansilo',
  },
};

/** One category of the panel: its live and closed types and the modules a type of it can default to. */
export interface AreaTypeSection {
  kind: PropertyLocationKind;
  modules: LocationModule[];
  /** "Standard for nye": what a new type of the kind starts with. */
  newDefaults: LocationModule[];
  /** Only a stable type carries an eBoard colour. */
  hasColor: boolean;
  types: AreaTypeModel[];
  /** "Afsluttede (n)" under the category's table. */
  closed: AreaTypeModel[];
}

/**
 * What a change does after its answer: `restore` puts its control back on a refusal, `done` runs on success.
 * `keepEnabled` (a rename, saved on blur) leaves the controls enabled, so the click that moved the focus lands and is
 * queued. `skip` is asked when a queued change is sent: true when it would no longer change anything.
 */
interface RunHooks {
  restore?: () => void;
  done?: () => void;
  keepEnabled?: boolean;
  skip?: () => boolean;
}

/** A change to send: `key` names what it does, so the same change is not queued twice. */
interface Change {
  key: string;
  request: () => Observable<OperationResult>;
  hooks: RunHooks;
}

/** What a name is compared by for "Findes allerede" (Skallen's noegle): case, spaces, "-", "_" and "." ignored. */
export function areaTypeNameKey(name: string): string {
  return name.toLowerCase().replace(/[\s\-_.]+/g, '');
}

/** The add row's line next to Tilføj (Skallen): a refusal, or what was added. */
export interface AddMessage {
  kind: 'error' | 'added';
  key: string;
  params?: {name: string};
}

function byOrder(a: AreaTypeModel, b: AreaTypeModel): number {
  return a.sortOrder - b.sortOrder || a.name.localeCompare(b.name);
}

/**
 * "Typer (hele kunden)": the customer's area types by category (Stalde, Rum, Udendørs). A type is renamed inline, its
 * default modules ("Standard for nye") ticked, a stable type given an eBoard colour, closed ("Afslut") and reopened
 * ("Genåbn") from its category's "Afsluttede (n)". A saved rename shows "Gemt" under the name for a moment (Skallen).
 * Every change goes to the server and the list is read again; one request runs at a time, a change made meanwhile
 * waits for it, and a refusal is shown as the server words it.
 */
@Component({
  selector: 'app-compliance-area-types-panel',
  imports: [DatePipe, FormsModule, MatIcon, TranslatePipe],
  templateUrl: './area-types-panel.component.html',
})
export class ComplianceAreaTypesPanelComponent implements OnInit {
  private service = inject(ComplianceAreaTypesService);
  private translate = inject(TranslateService);
  private destroyRef = inject(DestroyRef);

  readonly palette = AREA_TYPE_PALETTE;
  readonly moduleNameKeys = LOCATION_MODULE_NAME_KEYS;
  readonly moduleColumns = MODULE_COLUMNS;
  readonly moduleIcons = MODULE_ICONS;
  readonly sectionLabels = SECTION_LABELS;

  sections: AreaTypeSection[] = KINDS.map(kind => ({
    kind, modules: AREA_TYPE_DEFAULT_MODULES[kind], newDefaults: newTypeDefaults(kind),
    hasColor: kind === PropertyLocationKind.Stable, types: [], closed: [],
  }));
  /** The type whose rename was just saved: "Gemt" shows under its name; null otherwise. */
  readonly savedId = signal<number | null>(null);
  private savedTimer: ReturnType<typeof setTimeout> | undefined;
  /** "n navne · Bruges på n ejendomme"; null until read, and while it cannot be read (the line is left out). */
  usage: AreaTypeUsageModel | null = null;
  private usageReads = 0;
  /** The add row's name, per kind. */
  newNames: Record<number, string> = Object.fromEntries(KINDS.map(kind => [kind, '']));
  /** The add row's message, per kind; absent when there is none. */
  addMessages: Partial<Record<number, AddMessage>> = {};
  /**
   * `running`: a change is on its way, until the list is read again; changes made meanwhile wait in `queued`, in order.
   * `busy`: it also disables the controls (every change but a rename).
   */
  busy = false;
  error: string | null = null;
  private running?: Change;
  private queued: Change[] = [];

  constructor() {
    this.destroyRef.onDestroy(() => clearTimeout(this.savedTimer));
  }

  ngOnInit(): void {
    this.reload();
  }

  reload(): void {
    this.read();
  }

  /** Reads the list; `after` runs once it is read or failed. */
  private read(after: () => void = () => {}): void {
    this.service.list().pipe(requireAnswer(), finalize(after)).subscribe({
      next: result => {
        if (!result?.success) {
          this.showError(result);
          return;
        }
        const types = result.model ?? [];
        this.sections = this.sections.map(section => {
          const ofKind = types.filter(t => t.kind === section.kind);
          return {
            ...section,
            types: ofKind.filter(t => !t.closedAt).sort(byOrder),
            closed: ofKind.filter(t => !!t.closedAt).sort(byOrder),
          };
        });
        this.readUsage();
      },
      error: e => this.showError(e),
    });
  }

  /** The line above the list follows every read of it. A failure only hides the line: the list is what matters. */
  private readUsage(): void {
    // Only the latest read may set the line: an older answer arriving last would show stale numbers.
    const read = ++this.usageReads;
    const show = (usage: AreaTypeUsageModel | null) => {
      if (read === this.usageReads) {
        this.usage = usage;
      }
    };
    this.service.usage().pipe(requireAnswer()).subscribe({
      next: result => show(result?.success ? result.model : null),
      error: () => show(null),
    });
  }

  /** "Compliance, Halebid": the section's "Standard for nye", in the user's language. */
  newDefaultNames(section: AreaTypeSection): string {
    return section.newDefaults.map(m => this.translate.instant(this.moduleNameKeys[m])).join(', ');
  }

  // ------------------------------------------------------------------ changes

  rename(type: AreaTypeModel, input: HTMLInputElement): void {
    const name = input.value.trim();
    const restore = () => input.value = this.current(type).name;
    if (!name || name === this.current(type).name) {
      restore();
      return;
    }
    this.update(type, `name:${name}`, () => ({name}), {
      restore, keepEnabled: true, skip: () => name === this.current(type).name, done: () => this.showSaved(type.id),
    });
  }

  toggleModule(type: AreaTypeModel, module: LocationModule, target: HTMLInputElement): void {
    const checked = target.checked;
    // Worked out when it is sent, so a change queued before it on the same type is kept.
    this.update(type, `module:${module}:${checked}`, current => {
      const modules = current.modules.filter(m => m !== module);
      if (checked) {
        modules.push(module);
      }
      return {modules: modules.sort((a, b) => a - b)};
    }, {restore: () => target.checked = !checked});
  }

  setColor(type: AreaTypeModel, color: string | null): void {
    if (color !== type.color) {
      this.update(type, `color:${color}`, () => ({color}));
    }
  }

  /**
   * Tilføj is always enabled (Skallen): an empty name says "Skriv et navn.", a name any type already has (closed ones
   * too) says "Findes allerede: …", and an added type says so next to the button.
   */
  add(kind: PropertyLocationKind): void {
    this.addMessages = {};
    const name = this.newNames[kind].trim();
    if (!name) {
      this.addMessages[kind] = {kind: 'error', key: 'Compliance module: Write a name.'};
      return;
    }
    const nameKey = areaTypeNameKey(name);
    const existing = this.allTypes().find(t => areaTypeNameKey(t.name) === nameKey);
    if (existing) {
      const key = existing.closedAt
        ? 'Compliance module: Already exists: {{name}} (closed – reopen it)'
        : 'Compliance module: Already exists: {{name}}';
      this.addMessages[kind] = {kind: 'error', key, params: {name: existing.name}};
      return;
    }
    // A new type starts with its kind's "Standard for nye" and, as a stable, the first colour no type has; both can
    // be changed on its row. Worked out when it is sent, so a type added just before counts.
    this.run(`create:${kind}:${name}`, () => this.service.create({
      name, kind, modules: newTypeDefaults(kind),
      color: newTypeColor(kind, this.allTypes()),
    }), {
      done: () => {
        this.newNames[kind] = '';
        this.addMessages[kind] = {
          kind: 'added', key: 'Compliance module: {{name}} is added and can now be chosen on the properties.',
          params: {name},
        };
      },
    });
  }

  close(type: AreaTypeModel): void {
    this.run(`close:${type.id}`, () => this.service.close(type.id));
  }

  reopen(type: AreaTypeModel): void {
    this.run(`reopen:${type.id}`, () => this.service.reopen(type.id));
  }

  /**
   * The whole type with one change: the API replaces name, colour, modules and sortOrder together. The model is made
   * from the type as it is when the change is sent, and a saved change is kept on the type, so a later change never
   * sends older fields back, even when the list could not be read again.
   */
  private update(type: AreaTypeModel, key: string, change: (current: AreaTypeModel) => Partial<AreaTypeUpdateModel>,
                 hooks: RunHooks = {}): void {
    let current = type;
    let model: AreaTypeUpdateModel;
    this.run(`update:${type.id}:${key}`, () => {
      current = this.current(type);
      model = {
        name: current.name, color: current.color, modules: current.modules, sortOrder: current.sortOrder,
        ...change(current),
      };
      return this.service.update(type.id, model);
    }, {
      ...hooks,
      done: () => {
        Object.assign(current, model);
        hooks.done?.();
      },
    });
  }

  /** The type as the panel holds it now: the list may have been read again since `type` was shown. */
  private current(type: AreaTypeModel): AreaTypeModel {
    return this.allTypes().find(t => t.id === type.id) ?? type;
  }

  /** Every type the panel holds, live and closed. */
  private allTypes(): AreaTypeModel[] {
    return this.sections.flatMap(s => [...s.types, ...s.closed]);
  }

  /** "Gemt" under the renamed type for {@link AREA_TYPE_SAVED_MS}; a later rename moves it. */
  private showSaved(id: number): void {
    clearTimeout(this.savedTimer);
    this.savedId.set(id);
    this.savedTimer = setTimeout(() => this.savedId.set(null), AREA_TYPE_SAVED_MS);
  }

  /**
   * Sends one change, then reads the list again; a refused or failed change is put back and its reason shown. While a
   * change is on its way the next one waits, unless it repeats the change just before it (a double click, Enter and
   * then blur). Only the last one is compared, so tick, untick, tick still ends ticked.
   */
  private run(key: string, request: () => Observable<OperationResult>, hooks: RunHooks = {}): void {
    const change = {key, request, hooks};
    if (!this.running) {
      this.send(change);
    } else if ((this.queued.at(-1) ?? this.running).key !== key) {
      this.queued.push(change);
    }
  }

  /** Starts the change, which clears the last refusal; one that no longer changes anything is passed over. */
  private send(change: Change): void {
    const {restore, done, keepEnabled, skip} = change.hooks;
    if (skip?.()) {
      this.next();
      return;
    }
    this.running = change;
    this.busy = !keepEnabled;
    this.error = null;
    change.request().pipe(requireAnswer()).subscribe({
      next: result => {
        if (result?.success) {
          done?.();
        } else {
          restore?.();
          this.showError(result);
        }
        this.read(() => this.settled());
      },
      error: e => {
        restore?.();
        this.showError(e);
        this.read(() => this.settled());
      },
    });
  }

  /** The list was read (or not): the change is over, and the next one waiting is sent. */
  private settled(): void {
    this.busy = false;
    this.running = undefined;
    this.next();
  }

  private next(): void {
    const change = this.queued.shift();
    if (change) {
      this.send(change);
    }
  }

  private showError(error: unknown): void {
    this.error = complianceErrorMessage(error) ?? COMPLIANCE_GENERIC_ERROR;
  }
}
