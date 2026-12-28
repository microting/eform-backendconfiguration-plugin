import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, forkJoin, map} from 'rxjs';
import {ControlAppliesTo, ControlSetModel, ControlSetTemplateModel} from '../../models/compliance-control-sets.models';
import {
  ComplianceFolderModel,
  ComplianceTemplateListItemModel,
  ControlTemplateType,
} from '../../models/compliance-templates.models';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';

/** "Redigér kontrol" opens on the set; "Ny kontrol" on nothing. */
export interface ControlEditorDialogData {
  set: ControlSetModel | null;
}

/** One folder of "Vælg opgaver": its path ("Mappe › Undermappe"), or null for "Uden mappe", and its templates. */
export interface TemplateGroup {
  path: string | null;
  templates: ComplianceTemplateListItemModel[];
}

/** "Gælder for" of an own control's row, shown read only: new rows always apply to the property (E0, R2 = A). */
export const APPLIES_TO_LABELS: Record<ControlAppliesTo, string> = {
  [ControlAppliesTo.Property]: 'Compliance module: The property',
  [ControlAppliesTo.EachStable]: 'Compliance module: Each stable',
  [ControlAppliesTo.EachRoom]: 'Compliance module: Each room',
  [ControlAppliesTo.EachOutdoor]: 'Compliance module: Each outdoor',
};

/** By template id, the "Gælder for" labels of a set's rows when one of the template's rows is not the property. */
export function readOnlyAppliesTo(set: ControlSetModel | null): ReadonlyMap<number, string[]> {
  const byTemplate = new Map<number, ControlSetTemplateModel[]>();
  (set?.templates ?? []).forEach(r => byTemplate.set(r.controlTemplateId, [...(byTemplate.get(r.controlTemplateId) ?? []), r]));
  return new Map([...byTemplate]
    .filter(([, rows]) => rows.some(r => r.appliesTo !== ControlAppliesTo.Property))
    .map(([id, rows]) => [id, rows.map(r => APPLIES_TO_LABELS[r.appliesTo] ?? '')]));
}

export const NAME_REQUIRED = 'Compliance module: Give the control a name.';
export const NAME_TAKEN = 'Compliance module: The name is already in use.';
export const CHOOSE_A_TASK = 'Compliance module: Choose at least one task.';
const RESERVED_NAME = 'miljøtilsyn';

/**
 * The templates "Vælg opgaver" offers, grouped by folder path in the tree's order with "Uden mappe" last (Skallen
 * `grupper()`). A locked folder (Microting's Miljøtilsyn) and everything below it are left out, the templates in it
 * too, except `keep`: a copy of Miljøtilsyn already holds them, and its editor must show them ticked.
 */
export function templateGroups(folders: ComplianceFolderModel[], templates: ComplianceTemplateListItemModel[],
                                keep: ReadonlySet<number> = new Set()): TemplateGroup[] {
  const paths = new Map<number, {path: string; hidden: boolean}>();
  const order: number[] = [];
  const walk = (list: ComplianceFolderModel[], parent: string, hidden: boolean) => list.forEach(folder => {
    const path = parent ? `${parent} › ${folder.name}` : folder.name;
    const isHidden = hidden || folder.isLocked;
    paths.set(folder.id, {path, hidden: isHidden});
    order.push(folder.id);
    walk(folder.children ?? [], path, isHidden);
  });
  walk(folders, '', false);

  const offered = (t: ComplianceTemplateListItemModel) => {
    const folder = t.folderId === null ? undefined : paths.get(t.folderId);
    return !folder?.hidden || keep.has(t.id);
  };
  const groups: TemplateGroup[] = order
    .map(id => ({path: paths.get(id)!.path, templates: templates.filter(t => t.folderId === id && offered(t))}))
    .filter(g => g.templates.length);
  const without = templates.filter(t => t.folderId === null || !paths.has(t.folderId));
  return without.length ? [...groups, {path: null, templates: without}] : groups;
}

/**
 * The rows to save for the ticked templates, in the order ticked. A template the set already has keeps its rows (its
 * "Gælder for", shown read only, and fallback rhythm); a new one applies to the property, as the editor has no "Gælder
 * for" (E0, R2 = A), and the server gives an all-"Altid" template "Hver måned".
 */
export function rowsFor(selected: number[], existing: ControlSetTemplateModel[],
                        templates: ComplianceTemplateListItemModel[]): ControlSetTemplateModel[] {
  return selected.flatMap(id => {
    const kept = existing.filter(r => r.controlTemplateId === id);
    if (kept.length) {
      return kept;
    }
    const template = templates.find(t => t.id === id);
    return [{
      controlTemplateId: id, templateName: template?.name ?? '', sortOrder: 0, appliesTo: ControlAppliesTo.Property,
      fallbackRepeatType: null, fallbackRepeatEvery: null, rhythmText: '', fieldCount: template?.fieldCount ?? 0,
    }];
  }).map((row, i) => ({...row, sortOrder: i}));
}

/**
 * "Ny kontrol" and "Redigér kontrol" (Skallen `editor()`): "1 Navngiv" (Navn på kontrollen *) and "2 Vælg opgaver"
 * (N valgt), the scheduled templates grouped by folder with "Vælg alle i <mappe>". "Gem opsætning" saves the name and
 * the templates in one request; the dialog closes with the set's id.
 */
@Component({
  selector: 'app-compliance-control-editor-dialog',
  imports: [FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, MatIcon, TranslatePipe],
  templateUrl: './control-editor-dialog.component.html',
})
export class ComplianceControlEditorDialogComponent implements OnInit {
  private sets = inject(ComplianceControlSetsService);
  private templatesService = inject(ComplianceTemplatesService);
  private dialogRef = inject(MatDialogRef<ComplianceControlEditorDialogComponent, number>);
  readonly data = inject<ControlEditorDialogData>(MAT_DIALOG_DATA);

  name = this.data.set?.name ?? '';
  /** The ticked template ids, in the order ticked. */
  selected: number[] = [...new Set((this.data.set?.templates ?? []).map(r => r.controlTemplateId))];
  groups: TemplateGroup[] = [];
  templates: ComplianceTemplateListItemModel[] = [];
  loading = true;
  saving = false;
  error: string | null = null;

  ngOnInit(): void {
    forkJoin([
      this.templatesService.getFolders().pipe(requireSuccess()),
      this.templatesService.getTemplates({type: ControlTemplateType.ScheduledControl}).pipe(requireSuccess()),
    ]).subscribe({
      next: ([folders, templates]) => {
        this.templates = templates.model ?? [];
        // A row whose template is no longer a usable scheduled control has no box to untick: it goes on save.
        this.selected = this.selected.filter(id => this.templates.some(t => t.id === id));
        this.groups = templateGroups(folders.model ?? [], this.templates, new Set(this.selected));
        this.loading = false;
      },
      error: e => {
        this.loading = false;
        this.error = complianceErrorText(e);
      },
    });
  }

  /**
   * The "Gælder for" of the set's rows of a template when one of them is not the property (made before E1 or by
   * API): shown read only, and kept on save. Templates without such a row are not in the map.
   */
  readonly appliesToOf = readOnlyAppliesTo(this.data.set);

  isSelected(id: number): boolean {
    return this.selected.includes(id);
  }

  toggle(id: number, checked: boolean): void {
    if (!checked) {
      this.selected = this.selected.filter(x => x !== id);
    } else if (!this.isSelected(id)) {
      this.selected = [...this.selected, id];
    }
    if (this.selected.length && this.error === CHOOSE_A_TASK) {
      this.error = null;
    }
  }

  selectedIn(group: TemplateGroup): number {
    return group.templates.filter(t => this.isSelected(t.id)).length;
  }

  toggleGroup(group: TemplateGroup, checked: boolean): void {
    group.templates.forEach(t => this.toggle(t.id, checked));
  }

  save(): void {
    const name = this.name.trim();
    if (!name) {
      this.error = NAME_REQUIRED;
      return;
    }
    // The server checks the name against the other own controls; Microting's name is refused here at once.
    if (name.toLocaleLowerCase('da') === RESERVED_NAME) {
      this.error = NAME_TAKEN;
      return;
    }
    if (!this.selected.length) {
      this.error = CHOOSE_A_TASK;
      return;
    }
    const set = this.data.set;
    const model = {
      name, description: set?.description ?? null,
      templates: rowsFor(this.selected, set?.templates ?? [], this.templates),
    };
    this.error = null;
    this.saving = true;
    const save$: Observable<number> = set
      ? this.sets.updateSet(set.id, model).pipe(requireSuccess(), map(() => set.id))
      : this.sets.createSet(model).pipe(requireSuccess(), map(result => result.model));
    save$.subscribe({
      next: id => this.dialogRef.close(id),
      error: e => {
        this.saving = false;
        this.error = complianceErrorText(e);
      },
    });
  }

  cancel(): void {
    this.dialogRef.close();
  }
}
