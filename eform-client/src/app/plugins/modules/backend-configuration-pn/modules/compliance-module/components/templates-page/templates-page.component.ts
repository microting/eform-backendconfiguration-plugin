import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {Router} from '@angular/router';
import {MatIconButton} from '@angular/material/button';
import {MatCard} from '@angular/material/card';
import {MatCheckbox} from '@angular/material/checkbox';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {MatMenu, MatMenuItem, MatMenuTrigger} from '@angular/material/menu';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {EMPTY, Subject, Subscription, debounceTime, distinctUntilChanged, expand, finalize, forkJoin, switchMap} from 'rxjs';
import {
  ComplianceFolderModel,
  ComplianceTemplateListItemModel,
  ComplianceTemplateTranslationResultModel,
  ComplianceTemplateTranslationStatusModel,
  ControlTemplateType,
} from '../../models/compliance-templates.models';
import {
  COMPLIANCE_GENERIC_ERROR,
  ComplianceTemplatesService,
  complianceErrorMessage,
} from '../../services/compliance-templates.service';
import {
  COMPLIANCE_TEMPLATES_DRAG_TYPE,
  ComplianceFolderRow,
  ComplianceFolderTreeComponent,
  WITHOUT_FOLDER,
  flattenFolders,
  folderPathOf,
  foldersById,
  folderAndBelow,
  folderIndent,
} from '../folder-tree/folder-tree.component';
import {ComplianceTemplateUsageDialogComponent, TemplateUsageDialogData} from '../template-usage-dialog/template-usage-dialog.component';
import {ComplianceFeatureFlagsStore} from '../../services/compliance-feature-flags.store';
import {openTemplateTypeDialog} from '../template-type-dialog/template-type-dialog.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';

/** Where the module's pages live in the app. */
export const COMPLIANCE_TEMPLATES_URL = '/plugins/backend-configuration-pn/compliance-module/templates';

export const TEMPLATE_TYPE_LABELS: Record<ControlTemplateType, string> = {
  [ControlTemplateType.ScheduledControl]: 'Compliance module: Scheduled control',
  [ControlTemplateType.Logbook]: 'Compliance module: Logbook',
  [ControlTemplateType.BoardTask]: 'Compliance module: eBoard task',
};

/** The icon of each type, on its chip and in the rows (as in Skallen). */
export const TEMPLATE_TYPE_ICONS: Record<ControlTemplateType, string> = {
  [ControlTemplateType.ScheduledControl]: 'event_repeat',
  [ControlTemplateType.Logbook]: 'edit_note',
  [ControlTemplateType.BoardTask]: 'view_kanban',
};

export type TypeSort = 'off' | 'asc' | 'desc';
const NEXT_SORT: Record<TypeSort, TypeSort> = {off: 'asc', asc: 'desc', desc: 'off'};
const SORT_ICONS: Record<TypeSort, string> = {off: 'swap_vert', asc: 'arrow_upward', desc: 'arrow_downward'};
const ARIA_SORT: Record<TypeSort, string | null> = {off: null, asc: 'ascending', desc: 'descending'};

export const SEARCH_DEBOUNCE_MS = 300;

/** "Bruges på N ejendomme · M med egne punkter" as translation keys with their values; null when on no property. */
export function usageChip(row: ComplianceTemplateListItemModel): {key: string; params: Record<string, number>}[] | null {
  if (!row.propertyCount) {
    return null;
  }
  const parts = [{
    key: row.propertyCount === 1 ? 'Compliance module: Used on 1 property' : 'Compliance module: Used on {{count}} properties',
    params: {count: row.propertyCount},
  }];
  if (row.ownPointsPropertyCount) {
    parts.push({key: 'Compliance module: {{count}} with own points', params: {count: row.ownPointsPropertyCount}});
  }
  return parts;
}

/**
 * "Skabeloner": type chips, search, the folder tree beside the template list, and per row Redigér, Kopiér til egen
 * and Slet (not for a locked Microting template). "+ Ny tjekliste" creates a scheduled control in the selected
 * tenant folder and opens it in the editor. The list is filtered by the server (folder and the folders below it, or
 * "Uden mappe", type, name and points); "Alle skabeloner" and "Uden mappe" count the unfiltered list. Ticked rows
 * are moved together with "Flyt til mappe …" or by dragging them onto a folder; a tenant folder is dragged into
 * another. "Bruges på N ejendomme" opens the properties behind the count. "Oversæt N skabeloner" translates every
 * template that misses a translation in an active language.
 */
@Component({
  selector: 'app-compliance-templates-page',
  imports: [
    FormsModule, MatCard, MatCheckbox, MatIcon, MatIconButton, MatMenu, MatMenuItem, MatMenuTrigger, MatTooltip, TranslatePipe,
    ComplianceFolderTreeComponent, CompliancePageTitleComponent,
  ],
  templateUrl: './templates-page.component.html',
})
export class ComplianceTemplatesPageComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceTemplatesService);
  private router = inject(Router);
  private dialog = inject(MatDialog);
  private translate = inject(TranslateService);
  /** Logbooks on: "+ Ny tjekliste" asks for the type first, and rows get "Kopiér som …". */
  readonly flags = inject(ComplianceFeatureFlagsStore);

  readonly typeChips: {type: ControlTemplateType | null; label: string}[] = [
    {type: null, label: 'All'},
    ...[ControlTemplateType.ScheduledControl, ControlTemplateType.Logbook, ControlTemplateType.BoardTask]
      .map(type => ({type, label: TEMPLATE_TYPE_LABELS[type]})),
  ];
  readonly typeLabels = TEMPLATE_TYPE_LABELS;
  readonly typeIcons = TEMPLATE_TYPE_ICONS;
  readonly usageChip = usageChip;
  readonly folderIndent = folderIndent;

  folders: ComplianceFolderModel[] = [];
  private folderById = new Map<number, ComplianceFolderModel>();
  /** The list as the server sent it; `templates` is it in the shown order. */
  private loaded: ComplianceTemplateListItemModel[] = [];
  /** The Type column sort: off (server order), ascending or descending. */
  typeSort: TypeSort = 'off';
  /** The rows as shown: `loaded` in the Type order. */
  templates: ComplianceTemplateListItemModel[] = [];
  readonly sortIcons = SORT_ICONS;
  readonly ariaSort = ARIA_SORT;
  allCount = 0;
  withoutFolderCount = 0;
  /** The ticked rows ("N valgt"), by template id. */
  selected = new Set<number>();

  selectedFolderId: number | null = null;
  selectedType: ControlTemplateType | null = null;
  search = '';

  creating = false;
  newName = '';
  /** The type the create bar creates: a scheduled control unless the type dialog chose another. */
  newType = ControlTemplateType.ScheduledControl;
  /** The row whose "Slet" waits for confirmation. */
  deleting: ComplianceTemplateListItemModel | null = null;
  error: string | null = null;
  /** "Oversæt N skabeloner": N and whether the host can translate. */
  translationStatus: ComplianceTemplateTranslationStatusModel | null = null;
  translating = false;
  translationResult: ComplianceTemplateTranslationResultModel | null = null;

  private searchChanges = new Subject<string>();
  private reloads = new Subject<void>();
  private subscriptions = new Subscription();

  ngOnInit(): void {
    // switchMap: an answer for filters that changed meanwhile is dropped.
    this.subscriptions.add(this.reloads.pipe(
      switchMap(() => {
        const withoutFolder = this.selectedFolderId === WITHOUT_FOLDER;
        return this.service.getTemplates({
          folderId: withoutFolder ? null : this.selectedFolderId,
          ...(withoutFolder ? {withoutFolder: true} : {}),
          type: this.selectedType,
          search: this.search.trim() || null,
        });
      }),
    ).subscribe(result => {
      if (result?.success) {
        this.loaded = result.model ?? [];
        this.applyTypeSort();
        // A ticked row that left the list is no longer ticked.
        const shown = new Set(this.templates.map(t => t.id));
        this.selected = new Set([...this.selected].filter(id => shown.has(id)));
      }
    }));
    this.subscriptions.add(this.searchChanges.pipe(debounceTime(SEARCH_DEBOUNCE_MS), distinctUntilChanged())
      .subscribe(() => this.reloads.next()));
    this.refreshAll();
  }

  /** `templates` from `loaded`: the server's order, or a stable sort on the type's label (translated once). */
  private applyTypeSort(): void {
    if (this.typeSort === 'off') {
      this.templates = this.loaded;
      return;
    }
    const sign = this.typeSort === 'asc' ? 1 : -1;
    const labels = new Map(Object.entries(TEMPLATE_TYPE_LABELS)
      .map(([type, key]) => [Number(type), this.translate.instant(key) as string]));
    this.templates = [...this.loaded].sort((x, y) => sign * (labels.get(x.type) ?? '').localeCompare(labels.get(y.type) ?? ''));
  }

  /** Click on the Type header: off, then ascending, then descending, then off again. */
  toggleTypeSort(): void {
    this.typeSort = NEXT_SORT[this.typeSort];
    this.applyTypeSort();
  }

  ngOnDestroy(): void {
    this.subscriptions.unsubscribe();
  }

  /** The tree, the total and the list, after the page opens or a template or folder was added or removed. */
  refreshAll(): void {
    this.refreshTranslationStatus();
    forkJoin([this.service.getFolders(), this.service.getTemplates({})]).subscribe(([folders, all]) => {
      if (folders?.success) {
        this.folders = folders.model ?? [];
        this.folderById = foldersById(this.folders);
      }
      if (all?.success) {
        const allTemplates = all.model ?? [];
        this.allCount = allTemplates.length;
        // The server names no folder for a template whose folder is not live: that is "Uden mappe" too.
        this.withoutFolderCount = allTemplates.filter(t => t.folderName == null).length;
      }
    });
    this.reloads.next();
  }

  get showTranslateAll(): boolean {
    return !!this.translationStatus?.available && this.translationStatus.templateCount > 0;
  }

  private refreshTranslationStatus(): void {
    this.service.getTranslationStatus().subscribe({
      next: result => this.translationStatus = result?.success ? result.model : null,
      // The button is extra: without an answer it is simply not offered.
      error: () => this.translationStatus = null,
    });
  }

  /**
   * "Oversæt N skabeloner": the server fills the missing rows of one batch of templates per call, in every active
   * language; the page calls again while the count drops, so the button counts down as it goes.
   */
  translateAll(): void {
    this.error = null;
    this.translationResult = null;
    this.translating = true;
    // Again only while the count really drops, so a template the server can not fill never loops.
    let before = this.translationStatus?.templateCount ?? Number.MAX_SAFE_INTEGER;
    this.service.translateAll().pipe(
      expand(result => {
        const again = !!result?.success && !result.model.stopped && result.model.remaining > 0
          && result.model.remaining < before;
        before = result?.model?.remaining ?? 0;
        return again ? this.service.translateAll() : EMPTY;
      }),
      finalize(() => this.translating = false),
    ).subscribe({
      next: result => {
        if (!result?.success) {
          this.showError(result);
          return;
        }
        const sum = this.translationResult;
        // Counts add up over the calls; stopped and remaining are the last call's.
        this.translationResult = sum ? {
          ...result.model,
          templates: sum.templates + result.model.templates,
          translated: sum.translated + result.model.translated,
          untranslated: sum.untranslated + result.model.untranslated,
        } : result.model;
        if (this.translationStatus) {
          this.translationStatus = {...this.translationStatus, templateCount: result.model.remaining};
        }
      },
      error: e => this.showError(e),
    });
  }

  onTypeChip(type: ControlTemplateType | null): void {
    this.selectedType = type;
    this.reloads.next();
  }

  onFolderSelected(folderId: number | null): void {
    this.selectedFolderId = folderId;
    this.reloads.next();
  }

  onSearchChange(value: string): void {
    this.search = value;
    this.searchChanges.next(value.trim());
  }

  /** A locked Microting template is never moved, so it cannot be ticked. */
  get movableRows(): ComplianceTemplateListItemModel[] {
    return this.templates.filter(t => !t.isLocked);
  }

  get allSelected(): boolean {
    const movable = this.movableRows;
    return movable.length > 0 && movable.every(t => this.selected.has(t.id));
  }

  toggleRow(row: ComplianceTemplateListItemModel, checked: boolean): void {
    if (checked) {
      this.selected.add(row.id);
    } else {
      this.selected.delete(row.id);
    }
  }

  toggleAll(checked: boolean): void {
    this.selected = new Set(checked ? this.movableRows.map(t => t.id) : []);
  }

  /** The folders a template can be moved into: every tenant folder, in tree order. */
  get moveTargets(): ComplianceFolderRow[] {
    return flattenFolders(this.folders).filter(r => !r.folder.isLocked);
  }

  /** "Flyt til mappe …": the ticked templates into the folder, or out of every folder for null. */
  moveSelected(folderId: number | null): void {
    this.moveTemplates([...this.selected], folderId);
  }

  /** The templates into the folder, or out of every folder for null (the picker and a drop on the tree). */
  moveTemplates(templateIds: number[], folderId: number | null): void {
    if (!templateIds.length) {
      return;
    }
    this.error = null;
    this.service.moveTemplates({templateIds, folderId}).subscribe({
      next: result => {
        if (result?.success) {
          this.selected = new Set();
          this.refreshAll();
        } else {
          this.showError(result);
        }
      },
      error: e => this.showError(e),
    });
  }

  /** A dragged row carries itself, or every ticked row when it is ticked itself. */
  onTemplateDragStart(event: DragEvent, row: ComplianceTemplateListItemModel): void {
    if (row.isLocked || !event.dataTransfer) {
      return;
    }
    const ids = this.selected.has(row.id) ? [...this.selected] : [row.id];
    event.dataTransfer.setData(COMPLIANCE_TEMPLATES_DRAG_TYPE, ids.join(','));
    event.dataTransfer.effectAllowed = 'move';
  }

  /** A folder dropped into another folder (or onto "Alle skabeloner"): placed last among its new siblings. */
  onMoveFolder(event: {id: number; parentId: number | null}): void {
    const rows = flattenFolders(this.folders);
    const folder = rows.find(r => r.folder.id === event.id)?.folder;
    if (!folder) {
      return;
    }
    const siblings = event.parentId == null
      ? this.folders
      : rows.find(r => r.folder.id === event.parentId)?.folder.children ?? [];
    const sortOrder = Math.max(0, ...siblings.map(f => f.sortOrder)) + 1;
    this.error = null;
    this.service.updateFolder(folder.id, {name: folder.name, parentId: event.parentId, sortOrder}).subscribe({
      next: result => result?.success ? this.refreshAll() : this.showError(result),
      error: e => this.showError(e),
    });
  }

  openUsage(row: ComplianceTemplateListItemModel): void {
    const data: TemplateUsageDialogData = {templateId: row.id, name: row.name};
    this.dialog.open(ComplianceTemplateUsageDialogComponent, {data, minWidth: 420});
  }

  firstFields(row: ComplianceTemplateListItemModel): string {
    const labels = row.firstFieldLabels.filter(Boolean);
    return labels.length ? labels.join(' · ') + (row.fieldCount > labels.length ? ' …' : '') : '';
  }

  /** The Mappe column: the folder's whole path, or its name when the tree lacks it. */
  folderPath(row: ComplianceTemplateListItemModel): string {
    return folderPathOf(this.folderById, row.folderId) || (row.folderName ?? '');
  }

  /** A new or copied template goes into the selected folder, unless that is a locked Microting folder. */
  private get tenantFolderId(): number | null {
    const selected = flattenFolders(this.folders).find(r => r.folder.id === this.selectedFolderId)?.folder;
    return selected && !selected.isLocked ? selected.id : null;
  }

  onDeleteFolder(folderId: number): void {
    this.error = null;
    const tree = flattenFolders(this.folders).find(r => r.folder.id === folderId)?.folder;
    const removed = new Set(tree ? folderAndBelow(tree).map(f => f.id) : []);
    this.service.deleteFolderTree(folderId).subscribe({
      next: result => {
        if (!result?.success) {
          this.showError(result);
          return;
        }
        if (this.selectedFolderId != null && removed.has(this.selectedFolderId)) {
          this.selectedFolderId = null;
        }
        this.refreshAll();
      },
      error: e => this.showError(e),
    });
  }

  onCreateFolder(event: {name: string; parentId: number | null}): void {
    this.error = null;
    this.service.createFolder(event).subscribe({
      next: result => result?.success ? this.refreshAll() : this.showError(result),
      error: e => this.showError(e),
    });
  }

  /** With logbooks on, the type is chosen first ("Hvilken type tjekliste?"), then the name bar opens as before. */
  startCreate(): void {
    if (!this.flags.logbooks()) {
      this.openCreateBar(ControlTemplateType.ScheduledControl);
      return;
    }
    openTemplateTypeDialog(this.dialog, {mode: 'create'}).subscribe(type => this.openCreateBar(type));
  }

  private openCreateBar(type: ControlTemplateType): void {
    this.creating = true;
    this.newName = '';
    this.newType = type;
    this.error = null;
  }


  cancelCreate(): void {
    this.creating = false;
    this.newName = '';
  }

  submitCreate(): void {
    const name = this.newName.trim();
    if (!name) {
      return;
    }
    this.service.createTemplate({name, type: this.newType, folderId: this.tenantFolderId})
      .subscribe({
        next: result => result?.success ? this.openEditor(result.model) : this.showError(result),
        error: e => this.showError(e),
      });
  }

  edit(row: ComplianceTemplateListItemModel): void {
    this.openEditor(row.id);
  }

  /** "Kopiér som …" (logbooks on): the type dialog in copy mode, then a copy of that type. */
  copyAs(row: ComplianceTemplateListItemModel): void {
    this.error = null;
    openTemplateTypeDialog(this.dialog, {mode: 'copy', name: row.name, templateId: row.id})
      .subscribe(type => this.copy(row, type));
  }

  copy(row: ComplianceTemplateListItemModel, targetType?: ControlTemplateType): void {
    this.error = null;
    this.service.copyTemplate(row.id, targetType == null
      ? {folderId: this.tenantFolderId}
      : {folderId: this.tenantFolderId, targetType}).subscribe({
      next: result => result?.success ? this.openEditor(result.model) : this.showError(result),
      error: e => this.showError(e),
    });
  }

  askDelete(row: ComplianceTemplateListItemModel): void {
    this.error = null;
    this.deleting = row;
  }

  confirmDelete(): void {
    const row = this.deleting;
    this.deleting = null;
    if (!row) {
      return;
    }
    this.service.deleteTemplate(row.id).subscribe({
      next: result => result?.success ? this.refreshAll() : this.showError(result),
      error: e => this.showError(e),
    });
  }

  private openEditor(id: number): void {
    this.router.navigate([COMPLIANCE_TEMPLATES_URL, id]);
  }

  private showError(error: unknown): void {
    this.error = complianceErrorMessage(error) ?? COMPLIANCE_GENERIC_ERROR;
  }
}
