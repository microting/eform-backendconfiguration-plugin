import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIconButton} from '@angular/material/button';
import {MatCard} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {MatMenu, MatMenuItem, MatMenuTrigger} from '@angular/material/menu';
import {MatTabLink, MatTabNav, MatTabNavPanel} from '@angular/material/tabs';
import {MatTooltip} from '@angular/material/tooltip';
import {Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {
  Observable, Subject, Subscription, catchError, debounceTime, forkJoin, map, of, switchMap, tap,
} from 'rxjs';
import {CommonDictionaryModel} from 'src/app/common/models';
import {AppSettingsStateService} from 'src/app/modules/application-settings/components/store';
import {BackendConfigurationPnPropertiesService} from '../../../../services/backend-configuration-pn-properties.service';
import {
  WorkerBulkKind,
  WorkerBulkWorkerResultModel,
  WorkerLanguageOption,
  WorkerListRow,
  WorkerPropertyRefModel,
  WorkerRoleModel,
  WorkerTab,
  dayText,
  groupsSummary,
  hireMonthText,
  languageLabel,
  languageShortCode,
  propertyNamesText,
  referencePeriodTag,
  referencePeriodText,
  resignReasonLabel,
  workerFullName,
  workerInitials,
  workerLanguageOptions,
  workerPropertiesCell,
} from '../../models/compliance-workers.models';
import {WORKER_FUNCTION_COLUMNS} from '../../models/compliance-worker-functions.models';
import {MiljoeteamStatusModel} from '../../models/compliance-worker-groups.models';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {CompliancePropertiesService} from '../../services/compliance-properties.service';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceMiljoeteamBannerComponent} from '../miljoeteam-banner/miljoeteam-banner.component';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';
import {ComplianceWorkerResignDialogComponent, WorkerResignDialogData} from './resign-dialog/resign-dialog.component';
import {ComplianceWorkerPhotoComponent} from './worker-photo/worker-photo.component';
import {
  ComplianceWorkerBulkAssignDialogComponent,
  WorkerBulkDialogData,
  WorkerBulkDialogResult,
} from './bulk-assign/bulk-assign-dialog.component';
import {ComplianceWorkerImportDialogComponent, WorkerImportDialogResult} from './import/import-dialog.component';
import {
  ComplianceWorkerDialogComponent,
  WorkerDialogData,
  WorkerDialogResult,
} from './worker-dialog/worker-dialog.component';

export const WORKERS_SEARCH_DEBOUNCE_MS = 300;

/** Shown when the list did not arrive (a refusal without a reason, or no answer at all). */
export const WORKERS_LOAD_ERROR = 'Compliance workers: The workers could not be loaded';

/** A worker without a login gets Gravatar's default picture, as time planning's Planlægning. */
export const DEFAULT_WORKER_AVATAR = 'https://www.gravatar.com/avatar/?d=retro&s=32';

/** "Funktioner": "n af 6", and "n af 6 · standard" for a worker with the role's standard (Skallen), as a key and params. */
export function functionsText(row: Pick<WorkerListRow, 'functionsOn' | 'functionsTotal' | 'followsRoleStandard'>): {
  key: string; params: {on: number; total: number};
} {
  const key = row.followsRoleStandard ? 'Compliance workers: {{on}} of {{total}} · standard'
    : 'Compliance workers: {{on}} of {{total}}';
  return {key, params: {on: row.functionsOn, total: row.functionsTotal}};
}

/** "Funktioner": the six functions of Medarbejdere ▸ Opsætning (not the ones of a later version), with their icons. */
export const WORKER_LIST_FUNCTIONS = WORKER_FUNCTION_COLUMNS.filter(c => c.mode !== 'unavailable');

/**
 * "Medarbejdere" of Compliance (ny) (spec R9, Screens; P2): the tabs Aktive and Ophørte with their counts, the filters
 * (search, Rolle, Gruppe, Ejendom, Sprog) with Nulstil, and per row Redigér and Ophør (Aktive) or Genansæt (Ophørte).
 * The list is filtered by the server; an answer for filters that changed meanwhile is dropped. Genansæt is confirmed
 * inline, as Slet on Skabeloner. Opsætning is reached from the menu (Medarbejdere ▸ Opsætning).
 */
@Component({
  selector: 'app-compliance-workers-page',
  imports: [
    FormsModule, MatCard, MatIcon, MatIconButton, MatMenu, MatMenuItem, MatMenuTrigger, MatTabLink, MatTabNav,
    MatTabNavPanel, MatTooltip, TranslatePipe,
    CompliancePageTitleComponent, ComplianceWorkerPhotoComponent, ComplianceMiljoeteamBannerComponent,
  ],
  templateUrl: './workers-page.component.html',
  // Aktive / Ophørte as the Egenkontrol tabs (P1: Material's tab tokens, blue label and underline), the login avatar
  // and the function icons' colours (MM-1; their 16 px size is the theme's .compliance-fn-icons). The tab tokens are
  // the same as ComplianceModuleTabsComponent's: keep them in sync.
  styles: [`
    #complianceWorkersTabs {
      --mat-tab-active-indicator-color: var(--md-primary);
      --mat-tab-active-focus-indicator-color: var(--md-primary);
      --mat-tab-active-hover-indicator-color: var(--md-primary);
      --mat-tab-active-label-text-color: var(--md-primary);
      --mat-tab-active-focus-label-text-color: var(--md-primary);
      --mat-tab-active-hover-label-text-color: var(--md-primary);
      --mat-tab-inactive-label-text-color: var(--md-on-surface-variant);
      --mat-tab-label-text-size: 15px;
    }
    .complianceWorkersTabCount {
      margin-left: 6px;
      padding: 0 8px;
      border-radius: 999px;
      font-size: 12px;
      background: var(--md-surface-variant);
      color: var(--md-on-surface-variant);
    }
    .mdc-tab--active .complianceWorkersTabCount {
      background: var(--md-primary-container);
      color: var(--md-primary);
    }
    .complianceWorkerAvatar {
      display: block;
      width: 32px;
      height: 32px;
      border-radius: 50%;
      object-fit: cover;
    }
    .complianceWorkerFunctionIcon {
      color: var(--md-surface-variant);
    }
    .complianceWorkerFunctionIcon--on {
      color: var(--md-primary);
    }
  `],
})
export class ComplianceWorkersPageComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceWorkersService);
  private propertiesService = inject(BackendConfigurationPnPropertiesService);
  private compliancePropertiesService = inject(CompliancePropertiesService);
  private groupsService = inject(ComplianceWorkerGroupsService);
  private appSettings = inject(AppSettingsStateService);
  private dialog = inject(MatDialog);
  private router = inject(Router);

  readonly fullName = workerFullName;
  readonly hireMonth = hireMonthText;
  readonly day = dayText;
  readonly period = referencePeriodText;
  readonly periodTag = referencePeriodTag;
  readonly initials = workerInitials;
  readonly propertiesCell = workerPropertiesCell;
  readonly propertyNames = propertyNamesText;
  readonly functionIcons = WORKER_LIST_FUNCTIONS;

  /** For screen readers: the functions that are on, as the icons show them in colour only. */
  functionsOnText(row: WorkerListRow): string {
    return WORKER_LIST_FUNCTIONS.filter(f => row.functions?.includes(f.id)).map(f => f.label).join(', ');
  }
  readonly groups = groupsSummary;
  readonly functions = functionsText;
  readonly defaultAvatar = DEFAULT_WORKER_AVATAR;
  readonly reasonLabel = resignReasonLabel;
  readonly shortCode = languageShortCode;

  tab: WorkerTab = 'active';
  search = '';
  roleId: number | null = null;
  tagId: number | null = null;
  propertyId: number | null = null;
  languageCode: string | null = null;

  rows: WorkerListRow[] = [];
  activeCount = 0;
  resignedCount = 0;
  loaded = false;

  roles: WorkerRoleModel[] = [];
  tags: CommonDictionaryModel[] = [];
  /** Every live property with its town (the dialog groups them by town). */
  properties: WorkerPropertyRefModel[] = [];
  /** The active languages: bulk "Tildel sprog" offers only these (the server refuses others). */
  languages: WorkerLanguageOption[] = [];
  /** The Sprog filter and the dialog: Skallen's da, en and uk, then the other active languages. */
  languageOptions: WorkerLanguageOption[] = workerLanguageOptions([]);

  /** The row whose "Genansæt" waits for confirmation. */
  rehiring: WorkerListRow | null = null;
  error: string | null = null;
  /** The Miljøteam rule for the banner (R11); null until the ensure has answered, or when it failed. */
  miljoeteam: MiljoeteamStatusModel | null = null;
  /** The success text of the last "Tildel Miljøteam" or bulk "Tildel". */
  message: string | null = null;
  /** R13: the workers chosen for a bulk "Tildel" (Aktive only), by site id. */
  selected = new Set<number>();
  /** N6: the workers the last import created, marked "Importeret" until the page is left. */
  imported = new Set<number>();
  /** R13: the workers the last bulk "Tildel" could not change, with the reason. */
  bulkFailures: WorkerBulkWorkerResultModel[] = [];

  /** The search the last list call was sent with: the debounced search reloads only when it differs. */
  private loadedSearch = '';
  private reloads = new Subject<void>();
  private searchChanges = new Subject<string>();
  private subscriptions = new Subscription();

  ngOnInit(): void {
    this.subscriptions.add(this.reloads.pipe(
      switchMap(() => {
        this.loadedSearch = this.search.trim();
        return this.service.list({
          tab: this.tab, search: this.search, roleId: this.roleId, tagId: this.tagId, propertyId: this.propertyId,
          languageCode: this.languageCode,
        }).pipe(requireSuccess(), catchError(e => {
          this.error = complianceErrorText(e, WORKERS_LOAD_ERROR);
          return of(null);
        }));
      }),
    ).subscribe(result => {
      if (!result) {
        return;
      }
      this.error = null;
      this.rows = result.model?.rows ?? [];
      // Only the chosen workers still shown stay chosen (a tab or a filter changed the list).
      const shown = new Set(this.rows.map(r => r.siteId));
      this.selected = new Set([...this.selected].filter(id => shown.has(id)));
      this.activeCount = result.model?.activeCount ?? 0;
      this.resignedCount = result.model?.resignedCount ?? 0;
      this.loaded = true;
    }));
    this.subscriptions.add(this.searchChanges.pipe(debounceTime(WORKERS_SEARCH_DEBOUNCE_MS))
      .subscribe(search => {
        if (search !== this.loadedSearch) {
          this.reloads.next();
        }
      }));
    this.loadPickers();
    this.reloads.next();
  }

  ngOnDestroy(): void {
    this.subscriptions.unsubscribe();
  }

  /** The count of the tab shown: "Viser n af N". */
  get tabTotal(): number {
    return this.tab === 'active' ? this.activeCount : this.resignedCount;
  }

  get hasFilters(): boolean {
    return !!this.search.trim() || this.roleId != null || this.tagId != null || this.propertyId != null
      || this.languageCode != null;
  }

  setTab(tab: WorkerTab): void {
    if (tab === this.tab) {
      return;
    }
    this.tab = tab;
    this.rehiring = null;
    this.message = null;
    this.reloads.next();
  }

  onSearchChange(value: string): void {
    this.search = value;
    this.searchChanges.next(value.trim());
  }

  onFilterChange(): void {
    this.reloads.next();
  }

  resetFilters(): void {
    this.search = '';
    this.roleId = null;
    this.tagId = null;
    this.propertyId = null;
    this.languageCode = null;
    this.reloads.next();
  }

  /** R13: every row shown is chosen. */
  get allSelected(): boolean {
    return this.rows.length > 0 && this.rows.every(r => this.selected.has(r.siteId));
  }

  toggleSelected(siteId: number): void {
    if (!this.selected.delete(siteId)) {
      this.selected.add(siteId);
    }
  }

  /** The header box: every row shown, or none. */
  toggleAll(): void {
    this.selected = this.allSelected ? new Set() : new Set(this.rows.map(r => r.siteId));
  }

  clearSelection(): void {
    this.selected = new Set();
    this.bulkFailures = [];
    this.message = null;
  }

  /** R13: "Tildel ejendom / gruppe / sprog" for the chosen workers. */
  openBulk(kind: WorkerBulkKind): void {
    const rows = this.rows.filter(r => this.selected.has(r.siteId));
    if (!rows.length) {
      return;
    }
    this.message = null;
    this.bulkFailures = [];
    const data: WorkerBulkDialogData = {
      kind, rows, properties: this.properties, tags: this.tags, languages: this.languages,
    };
    this.dialog.open<ComplianceWorkerBulkAssignDialogComponent, WorkerBulkDialogData, WorkerBulkDialogResult>(
      ComplianceWorkerBulkAssignDialogComponent, {data, minWidth: 560, maxWidth: '95vw'})
      .afterClosed().subscribe(result => {
        if (!result) {
          return;
        }
        this.message = result.message;
        this.bulkFailures = result.failures;
        this.selected = new Set();
        this.changed();
      });
  }

  /** N6 "Importér medarbejdere": after "Luk" the list reloads and the imported workers are marked. */
  openImport(): void {
    this.message = null;
    this.dialog.open<ComplianceWorkerImportDialogComponent, void, WorkerImportDialogResult>(
      ComplianceWorkerImportDialogComponent, {minWidth: 720, maxWidth: '95vw'})
      .afterClosed().subscribe(result => {
        if (!result) {
          return;
        }
        this.imported = new Set(result.importedSiteIds);
        this.changed();
      });
  }

  /** "Sprog": the label of the language (a translation key or a name), else its code. */
  languageName(code: string): string {
    return languageLabel(this.languageOptions, code);
  }

  /** "Grupper" (R11). */
  openGroups(): void {
    this.router.navigate([`${COMPLIANCE_MODULE_URL}/worker-groups`]);
  }

  openCreate(): void {
    this.openWorkerDialog(null);
  }

  edit(row: WorkerListRow): void {
    this.openWorkerDialog(row);
  }

  resign(row: WorkerListRow): void {
    this.message = null;
    const data: WorkerResignDialogData = {row};
    this.dialog.open<ComplianceWorkerResignDialogComponent, WorkerResignDialogData, boolean>(
      ComplianceWorkerResignDialogComponent, {data, minWidth: 480, maxWidth: '95vw'})
      .afterClosed().subscribe(resigned => {
        if (resigned) {
          this.changed();
        }
      });
  }

  askRehire(row: WorkerListRow): void {
    this.error = null;
    this.message = null;
    this.rehiring = row;
  }

  confirmRehire(): void {
    const row = this.rehiring;
    this.rehiring = null;
    if (!row) {
      return;
    }
    this.service.rehire(row.siteId).pipe(requireSuccess()).subscribe({
      next: () => this.changed(),
      error: e => (this.error = complianceErrorText(e)),
    });
  }

  /** "Tildel Miljøteam" saved: its text, the list and the rule again. */
  onMiljoeteamAssigned(text: string): void {
    this.message = text;
    this.changed();
  }

  /** A save that can change groups or property access: the list and the Miljøteam rule again. */
  private changed(): void {
    this.reloads.next();
    this.ensureMiljoeteam().subscribe();
  }

  /** Miljøteam on first use (M9), and the banner's coverage. A failure leaves the banner hidden. */
  private ensureMiljoeteam(): Observable<MiljoeteamStatusModel | null> {
    return this.groupsService.ensureMiljoeteam().pipe(
      requireSuccess(),
      map(r => r.model ?? null),
      catchError(() => of(null)),
      tap(status => (this.miljoeteam = status)),
    );
  }

  private openWorkerDialog(row: WorkerListRow | null): void {
    this.message = null;
    const data: WorkerDialogData = {
      row, roles: this.roles, tags: this.tags, properties: this.properties,
      languages: workerLanguageOptions(this.languages, row?.languageCode),
    };
    this.dialog.open<ComplianceWorkerDialogComponent, WorkerDialogData, WorkerDialogResult>(
      ComplianceWorkerDialogComponent, {data, minWidth: 640, maxWidth: '95vw'})
      .afterClosed().subscribe(result => {
        if (!result) {
          return;
        }
        if ('saved' in result) {
          // A save can change groups or property access: the Miljøteam rule too.
          this.changed();
        } else if (result.photoChanged) {
          // A photo is saved at once (N7), so even a cancelled Redigér may have changed the list.
          this.reloads.next();
        }
        if (result.resign && row) {
          this.resign(row);
        }
      });
  }

  /** Roles, groups, properties and languages for the filters and the dialog; a failed read leaves its list empty. */
  private loadPickers(): void {
    // requireSuccess turns a refusal and the interceptor's empty completion into an error, so forkJoin always emits.
    const safe = <R extends {success?: boolean; model?: unknown}, T>(source: Observable<R>, pick: (result: R) => T[])
      : Observable<T[]> => source.pipe(requireSuccess(), map(pick), catchError(() => of([] as T[])));
    // The Gruppe picker and filter list the groups of Grupper (R11), after the ensure so Miljøteam is among them.
    const groups = this.ensureMiljoeteam().pipe(switchMap(() => safe(this.groupsService.list(),
      r => (r.model?.groups ?? []).map(g => ({id: g.tagId, name: g.name}) as CommonDictionaryModel))));
    forkJoin([
      safe(this.service.roles(), r => [...(r.model ?? [])].sort((a, b) => a.sortOrder - b.sortOrder)),
      groups,
      safe(this.propertiesService.getAllPropertiesDictionary(), r => r.model ?? []),
      // The towns for the dialog's grouping; without them every property is "Uden by".
      safe(this.compliancePropertiesService.list({}), r => r.model?.items ?? []),
      safe(this.appSettings.getLanguages(), r => (r.model?.languages ?? []).filter(l => l.isActive)
        .map(l => ({languageCode: l.languageCode, name: l.name}))),
    ]).subscribe(([roles, tags, properties, overview, languages]) => {
      const towns = new Map(overview.map(p => [p.id, p.city]));
      this.roles = roles;
      this.tags = tags;
      this.properties = properties.map(p => ({id: p.id, name: p.name, city: towns.get(p.id) ?? null}));
      this.languages = languages;
      this.languageOptions = workerLanguageOptions(languages);
    });
  }

}
