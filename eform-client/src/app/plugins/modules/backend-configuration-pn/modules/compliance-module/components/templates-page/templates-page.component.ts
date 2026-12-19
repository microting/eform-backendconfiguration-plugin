import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {Router} from '@angular/router';
import {MatIconButton} from '@angular/material/button';
import {MatCard} from '@angular/material/card';
import {MatIcon} from '@angular/material/icon';
import {MatMenu, MatMenuItem, MatMenuTrigger} from '@angular/material/menu';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslatePipe} from '@ngx-translate/core';
import {Subject, Subscription, debounceTime, distinctUntilChanged, forkJoin, switchMap} from 'rxjs';
import {
  ComplianceFolderModel,
  ComplianceTemplateListItemModel,
  ControlTemplateType,
} from '../../models/compliance-templates.models';
import {
  COMPLIANCE_GENERIC_ERROR,
  ComplianceTemplatesService,
  complianceErrorMessage,
} from '../../services/compliance-templates.service';
import {ComplianceFolderTreeComponent, flattenFolders} from '../folder-tree/folder-tree.component';
import {ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';

/** Where the module's pages live in the app. */
export const COMPLIANCE_TEMPLATES_URL = '/plugins/backend-configuration-pn/compliance-module/templates';

export const TEMPLATE_TYPE_LABELS: Record<ControlTemplateType, string> = {
  [ControlTemplateType.ScheduledControl]: 'Compliance module: Scheduled control',
  [ControlTemplateType.Logbook]: 'Compliance module: Logbook',
  [ControlTemplateType.BoardTask]: 'Compliance module: eBoard task',
};

export const SEARCH_DEBOUNCE_MS = 300;

/**
 * "Skabeloner": type chips, search, the folder tree beside the template list, and per row Redigér, Kopiér til egen
 * and Slet (not for a locked Microting template). "+ Ny tjekliste" creates a scheduled control in the selected
 * tenant folder and opens it in the editor. The list is filtered by the server (folder and the folders below it,
 * type, name); "Alle skabeloner" counts the unfiltered list.
 */
@Component({
  selector: 'app-compliance-templates-page',
  imports: [
    FormsModule, MatCard, MatIcon, MatIconButton, MatMenu, MatMenuItem, MatMenuTrigger, MatTooltip, TranslatePipe,
    ComplianceFolderTreeComponent, ComplianceModuleTabsComponent,
  ],
  templateUrl: './templates-page.component.html',
})
export class ComplianceTemplatesPageComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceTemplatesService);
  private router = inject(Router);

  readonly typeChips: {type: ControlTemplateType | null; label: string}[] = [
    {type: null, label: 'All'},
    ...[ControlTemplateType.ScheduledControl, ControlTemplateType.Logbook, ControlTemplateType.BoardTask]
      .map(type => ({type, label: TEMPLATE_TYPE_LABELS[type]})),
  ];
  readonly typeLabels = TEMPLATE_TYPE_LABELS;

  folders: ComplianceFolderModel[] = [];
  templates: ComplianceTemplateListItemModel[] = [];
  allCount = 0;

  selectedFolderId: number | null = null;
  selectedType: ControlTemplateType | null = null;
  search = '';

  creating = false;
  newName = '';
  /** The row whose "Slet" waits for confirmation. */
  deleting: ComplianceTemplateListItemModel | null = null;
  error: string | null = null;

  private searchChanges = new Subject<string>();
  private reloads = new Subject<void>();
  private subscriptions = new Subscription();

  ngOnInit(): void {
    // switchMap: an answer for filters that changed meanwhile is dropped.
    this.subscriptions.add(this.reloads.pipe(
      switchMap(() => this.service.getTemplates({
        folderId: this.selectedFolderId,
        type: this.selectedType,
        search: this.search.trim() || null,
      })),
    ).subscribe(result => {
      if (result?.success) {
        this.templates = result.model ?? [];
      }
    }));
    this.subscriptions.add(this.searchChanges.pipe(debounceTime(SEARCH_DEBOUNCE_MS), distinctUntilChanged())
      .subscribe(() => this.reloads.next()));
    this.refreshAll();
  }

  ngOnDestroy(): void {
    this.subscriptions.unsubscribe();
  }

  /** The tree, the total and the list, after the page opens or a template or folder was added or removed. */
  refreshAll(): void {
    forkJoin([this.service.getFolders(), this.service.getTemplates({})]).subscribe(([folders, all]) => {
      if (folders?.success) {
        this.folders = folders.model ?? [];
      }
      if (all?.success) {
        this.allCount = (all.model ?? []).length;
      }
    });
    this.reloads.next();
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

  firstFields(row: ComplianceTemplateListItemModel): string {
    const labels = row.firstFieldLabels.filter(Boolean);
    return labels.length ? labels.join(', ') + (row.fieldCount > labels.length ? ' …' : '') : '';
  }

  /** A new or copied template goes into the selected folder, unless that is a locked Microting folder. */
  private get tenantFolderId(): number | null {
    const selected = flattenFolders(this.folders).find(r => r.folder.id === this.selectedFolderId)?.folder;
    return selected && !selected.isLocked ? selected.id : null;
  }

  onCreateFolder(event: {name: string; parentId: number | null}): void {
    this.error = null;
    this.service.createFolder(event).subscribe({
      next: result => result?.success ? this.refreshAll() : this.showError(result),
      error: e => this.showError(e),
    });
  }

  startCreate(): void {
    this.creating = true;
    this.newName = '';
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
    this.service.createTemplate({name, type: ControlTemplateType.ScheduledControl, folderId: this.tenantFolderId})
      .subscribe({
        next: result => result?.success ? this.openEditor(result.model) : this.showError(result),
        error: e => this.showError(e),
      });
  }

  edit(row: ComplianceTemplateListItemModel): void {
    this.openEditor(row.id);
  }

  copy(row: ComplianceTemplateListItemModel): void {
    this.error = null;
    this.service.copyTemplate(row.id, {folderId: this.tenantFolderId}).subscribe({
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
