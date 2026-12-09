import {Component, ElementRef, OnDestroy, OnInit, QueryList, ViewChildren, inject} from '@angular/core';
import {AutoUnsubscribe} from 'ngx-auto-unsubscribe';
import {ActivatedRoute, Router, RouterOutlet} from '@angular/router';
import {AppMenuStateService} from 'src/app/common/store';
import {PaginationModel} from 'src/app/common/models';
import {Store} from '@ngrx/store';
import {Subscription, forkJoin, skip} from 'rxjs';
import {MatDialog} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {dialogConfigHelper} from 'src/app/common/helpers';
import {AdhocFolderModel, AdhocFolderSummaryModel, AdhocTaskModel} from '../../../../models';
import {AdhocListTab, selectAdhocFilters} from '../../../../state';
import {radioKeyTarget} from '../../adhoc-display.util';
import {BackendConfigurationPnAdhocFoldersService, BackendConfigurationPnAdhocService} from '../../../../services';
import {
  AdhocFolderSelection,
  AdhocFolderTreeComponent,
} from '../../../../components/adhoc-folder-tree/adhoc-folder-tree.component';
import {adhocFolderOptions} from '../../../../components/adhoc-folder-tree/adhoc-folder-tree.util';
import {AdhocFolderDeleteModalComponent, AdhocFolderDeleteModalData} from '../adhoc-folder-delete-modal/adhoc-folder-delete-modal.component';
import {AdhocStateService, isAdhocLeaderRole} from '../store';
import {AdhocTaskDrawerComponent, AdhocTaskDrawerCloseResult, AdhocTaskDrawerData} from '../adhoc-task-drawer/adhoc-task-drawer.component';
import {AdhocDeleteModalComponent} from '../adhoc-delete-modal/adhoc-delete-modal.component';
import {AdhocCopyModalComponent} from '../adhoc-copy-modal/adhoc-copy-modal.component';
import {AdhocCompleteModalComponent} from '../adhoc-complete-modal/adhoc-complete-modal.component';
import {AdhocRulesComponent} from '../adhoc-rules/adhoc-rules.component';
import {AdhocPeriodFilterComponent} from '../adhoc-period-filter/adhoc-period-filter.component';
import {AdhocPeriodValue} from '../../adhoc-period.util';
import {NgIf, NgFor} from '@angular/common';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {MatIcon} from '@angular/material/icon';
import {MatIconButton} from '@angular/material/button';
import {MatCard} from '@angular/material/card';
import {MatTooltip} from '@angular/material/tooltip';
import {FormsModule} from '@angular/forms';
import {MtxSelect, MtxSelectOptionTemplate} from '@ng-matero/extensions/select';
import {EformPaginationComponent} from 'src/app/common/modules/eform-shared/components';
import {AdhocFiltersComponent} from '../adhoc-filters/adhoc-filters.component';
import {AdhocTableComponent} from '../adhoc-table/adhoc-table.component';

/**
 * Top bar + Overblik data orchestration for the "Adhoc overblik" dashboard
 * (M5/F4, extended F5/F7/F8). The Overblik view (toolbar filters + table)
 * is embedded directly in this component's own template (not a routed
 * child - see the routing decision note in adhoc.routing.ts); only
 * Regler is an actual nested route (`rules`), rendered through the
 * `<router-outlet>` below.
 */
@AutoUnsubscribe()
@Component({
  selector: 'app-adhoc-container',
  imports: [NgIf, NgFor, FormsModule, TranslatePipe, RouterOutlet, MatIcon, MatIconButton, MatCard, MatTooltip, MtxSelect, MtxSelectOptionTemplate, EformPaginationComponent, AdhocFiltersComponent, AdhocTableComponent, AdhocFolderTreeComponent, AdhocPeriodFilterComponent],
  templateUrl: './adhoc-container.component.html',
})
export class AdhocContainerComponent implements OnInit, OnDestroy {
  private router = inject(Router);
  private route = inject(ActivatedRoute);
  private appMenuStateService = inject(AppMenuStateService);
  private store = inject(Store);
  private dialog = inject(MatDialog);
  private overlay = inject(Overlay);
  private adhocService = inject(BackendConfigurationPnAdhocService);
  private foldersService = inject(BackendConfigurationPnAdhocFoldersService);
  private translate = inject(TranslateService);
  public adhocStateService = inject(AdhocStateService);

  // Resolved once in ngOnInit — getTitleByUrl subscribes to the menu store
  // internally without unsubscribing, so calling it from the template would
  // leak one subscription per change-detection tick (same rationale as
  // TaskManagementContainerComponent).
  public pageTitle: string = '';

  tasks: AdhocTaskModel[] = [];
  counts = {toDistribute: 0, open: 0, done: 0, archived: 0};

  // --- Folder pane (spec §12, §18 Web 7) ---
  folders: AdhocFolderModel[] = [];
  summary: AdhocFolderSummaryModel = {allOpenCount: 0, noFolderOpenCount: 0};
  /**
   * me.role owner/adhoc/leader (the server's IsLeaderAnywhere): folder management, bulk move and Regler. Enforcement
   * off makes every web user "owner", so everything stays visible. False until `me` loads, and when it is refused.
   */
  isLeader = false;
  /** Page-local selection (N10): cleared on any page, tab, filter or folder change. */
  selectedTaskIds = new Set<number>();
  /** The rows a running row drag carries (set on dragstart, read on the tree's drop). */
  draggedTaskIds: number[] = [];
  bulkMoveValue: number | null = null;

  /** "Uden mappe" first (value 0), then the folders; rebuilt with the folders so ng-select keeps one reference. */
  bulkMoveItems: {id: number; label: string; depth: number}[] = [];

  /** True while a refresh-button reload is in flight; disables the button (#1379). */
  refreshing = false;

  /** The routed Regler component while it is active, so refresh can reload it. */
  private rulesComponent?: AdhocRulesComponent;

  private selectAdhocFilters$ = this.store.select(selectAdhocFilters);

  /** The tab buttons, in `tabs` order and Regler last; the arrow keys move focus along them. */
  @ViewChildren('tabOption') tabOptions: QueryList<ElementRef<HTMLButtonElement>>;

  /** The list's tabs (spec §18 Web 1), left to right. */
  readonly tabs: {tab: AdhocListTab; labelKey: string; icon?: string}[] = [
    {tab: 'toDistribute', labelKey: 'To distribute', icon: 'inbox'},
    {tab: 'open', labelKey: 'Open tasks'},
    {tab: 'done', labelKey: 'Finished tasks'},
    {tab: 'archived', labelKey: 'Archived'},
  ];

  titleSub$: Subscription;
  filtersSub$: Subscription;
  getTasksSub$: Subscription;
  meSub$: Subscription;
  langSub$: Subscription;
  foldersSub$: Subscription;
  folderOpSub$: Subscription;
  moveTasksSub$: Subscription;

  /**
   * The server answered 403: with AdhocAccessEnforced on, a user without any Adhoc role (no adhoc_enable, Leder site
   * or property) is refused. The page shows "Ingen adgang til Adhoc" instead of the table; the session stays.
   */
  get accessDenied(): boolean {
    return this.adhocStateService.accessDenied === true;
  }
  loadReferenceDataSub$: Subscription;
  viewTaskSub$: Subscription;
  editTaskSub$: Subscription;
  archiveTaskSub$: Subscription;

  get activeTab(): AdhocListTab {
    return this.adhocStateService.currentFilters?.tab ?? 'open';
  }

  get pagination() {
    return this.adhocStateService.currentPagination;
  }

  ngOnInit(): void {
    this.titleSub$ = this.appMenuStateService.leftAppMenus$.subscribe(() => {
      this.pageTitle = this.appMenuStateService.getTitleByUrl(this.router.url);
    });

    // Any filter change (toolbar filters, F6) re-fetches page 1 - the state
    // facade (AdhocStateService.updateFilters) already resets pagination to
    // page 1 as part of the same user action, so this single subscription
    // is enough (no separate pagination subscription - mirrors
    // TaskManagementContainerComponent's own skip(1) pattern).
    this.filtersSub$ = this.selectAdhocFilters$.pipe(skip(1)).subscribe(() => {
      this.clearSelection();
      this.updateTable();
    });

    this.adhocStateService.resetReferenceData();
    this.meSub$ = this.adhocStateService.getMe().subscribe({
      next: (me) => {
        this.isLeader = isAdhocLeaderRole(me);
        this.leaveRulesUnlessLeader();
      },
      error: (err: unknown) => {
        this.onAdhocError(err);
        this.leaveRulesUnlessLeader();
      },
    });
    this.loadFolders();
    this.langSub$ = this.translate.onLangChange.subscribe(() => this.rebuildBulkMoveItems());
    this.loadReferenceDataSub$ = this.adhocStateService.loadProperties().subscribe({
      error: (err: unknown) => this.onAdhocError(err),
    });
    this.adhocStateService.loadTags().subscribe({error: (err: unknown) => this.onAdhocError(err)});

    this.updateTable();
  }

  ngOnDestroy(): void {
  }

  // `route.snapshot` is replaced on every navigation (including browser
  // back/forward), so the getter follows the URL without a router-events
  // subscription.
  /** The list tab shown as selected: none while Regler is open. */
  get selectedTab(): AdhocListTab | null {
    return this.isRulesView ? null : this.activeTab;
  }

  /** Regler's place in the roving tab order: after the list tabs (its button is rendered after them). */
  get rulesTabIndex(): number {
    return this.tabs.length;
  }

  /** An employee, or a `me` that failed, on …/rules lands on the list (the outlet waits for `isLeader`). */
  private leaveRulesUnlessLeader(): void {
    if (!this.isLeader && this.isRulesView) {
      this.router.navigate(['./'], {relativeTo: this.route});
    }
  }

  get isRulesView(): boolean {
    return this.route.snapshot.firstChild?.routeConfig?.path === 'rules';
  }

  /** The period row (spec §18 Web 5) belongs to Udførte and Arkiverede. */
  get showPeriod(): boolean {
    return !this.isRulesView && (this.activeTab === 'done' || this.activeTab === 'archived');
  }

  /** The tenant's day, for the period row. */
  get today(): string {
    return this.adhocStateService.today;
  }

  onRulesTab(): void {
    if (!this.isRulesView) {
      this.router.navigate(['rules'], {relativeTo: this.route});
    }
  }

  onPeriodChange(value: AdhocPeriodValue): void {
    this.adhocStateService.selectPeriod(value);
  }

  /** Roving focus over `options` (radioKeyTarget's keys): selects the target option and moves focus to it. */
  private roving(
    event: KeyboardEvent,
    index: number,
    options: QueryList<ElementRef<HTMLButtonElement>> | undefined,
    select: (next: number) => void,
  ): void {
    const next = radioKeyTarget(event.key, index, options?.length ?? 0);
    if (next == null) {
      return;
    }
    event.preventDefault();
    select(next);
    options?.get(next)?.nativeElement.focus();
  }

  /** From Regler, a list tab goes back to the list and (re)selects that tab, which reloads it. */
  onTabSelect(tab: AdhocListTab): void {
    if (this.isRulesView) {
      this.router.navigate(['./'], {relativeTo: this.route});
    } else if (tab === this.activeTab) {
      return;
    }
    this.adhocStateService.selectTab(tab);
  }

  /** Tablist keyboard behaviour: arrows, Home and End select a tab and move focus to it (roving tabindex). */
  onTabKeydown(event: KeyboardEvent, index: number): void {
    this.roving(event, index, this.tabOptions, (next) =>
      next === this.rulesTabIndex ? this.onRulesTab() : this.onTabSelect(this.tabs[next].tab));
  }

  tabCount(tab: AdhocListTab): number {
    return this.counts[tab] ?? 0;
  }

  /**
   * Refresh button (#1379): re-fetches the active view with its current
   * filters, pagination and status tab - Overblik through `updateTable()`
   * (which also refreshes the status counts), Regler through the routed
   * component's own `reload()`. Ignored while a refresh is in flight.
   */
  refresh(): void {
    if (this.refreshing) {
      return;
    }
    const reload = this.isRulesView ? this.rulesComponent?.reload() : this.updateTable();
    if (!reload) {
      return;
    }
    if (!this.isRulesView) {
      this.loadFolders();
    }
    this.refreshing = true;
    // Runs on completion, error or unsubscribe - and immediately when the
    // request already finished synchronously.
    reload.add(() => (this.refreshing = false));
  }

  onOutletActivate(component: unknown): void {
    this.rulesComponent = component instanceof AdhocRulesComponent ? component : undefined;
  }

  onOutletDeactivate(): void {
    this.rulesComponent = undefined;
  }

  /** A 403 shows the no-access state; any other failure was already shown by HttpErrorInterceptor. */
  private onAdhocError(err: unknown): void {
    this.adhocStateService.markAccessDenied(err);
  }

  updateTable(): Subscription {
    // The newest request wins: an older reply must not overwrite the list after a quick filter or page change.
    this.getTasksSub$?.unsubscribe();
    this.getTasksSub$ = this.adhocStateService.getTasks().subscribe({
      next: (data) => {
        if (data && data.success && data.model) {
          this.tasks = data.model.entities;
          this.counts = {
            toDistribute: data.model.toDistributeCount ?? 0,
            open: data.model.openCount,
            done: data.model.completedCount,
            archived: data.model.archivedCount,
          };
        }
      },
      // HttpErrorInterceptor already shows other failures to the user; handled here
      // so they do not also reach RxJS's unhandled-error path.
      error: (err: unknown) => this.onAdhocError(err),
    });
    return this.getTasksSub$;
  }

  onPaginationChanged(pagination: PaginationModel): void {
    this.clearSelection();
    this.adhocStateService.changePage(pagination);
    this.updateTable();
  }

  /** The list changed in a way that can move open counts: reload rows and the tree. */
  private reloadListAndTree(): void {
    this.updateTable();
    this.loadFolders();
  }

  // -----------------------------------------------------------------
  // Folder pane
  // -----------------------------------------------------------------

  get folderSelection(): AdhocFolderSelection {
    const f = this.adhocStateService.currentFilters;
    return {folderId: f?.folderId ?? null, noFolder: !!f?.noFolder};
  }

  /** GET folders + summary; a selected folder that no longer exists falls back to "Alle opgaver". */
  loadFolders(): Subscription {
    this.foldersSub$ = forkJoin([this.foldersService.getFolders(), this.foldersService.getFolderSummary()]).subscribe({
      next: ([foldersRes, summaryRes]) => {
        if (foldersRes && foldersRes.success) {
          this.folders = foldersRes.model ?? [];
          this.rebuildBulkMoveItems();
          const selectedId = this.adhocStateService.currentFilters?.folderId;
          if (selectedId != null && !this.folders.some((f) => f.id === selectedId)) {
            this.adhocStateService.selectFolder({folderId: null, noFolder: false});
          }
        }
        if (summaryRes && summaryRes.success && summaryRes.model) {
          this.summary = summaryRes.model;
        }
      },
      error: (err: unknown) => this.onAdhocError(err),
    });
    return this.foldersSub$;
  }

  /** "Uden mappe" (value 0, translated) first, then every folder by path. */
  private rebuildBulkMoveItems(): void {
    this.bulkMoveItems = [
      {id: 0, label: this.translate.instant('No folder'), depth: 0},
      ...adhocFolderOptions(this.folders),
    ];
  }

  onFolderSelection(sel: AdhocFolderSelection): void {
    this.adhocStateService.selectFolder(sel);
  }

  onFolderLinkClick(folderId: number): void {
    this.onFolderSelection({folderId, noFolder: false});
  }

  onCreateFolder(e: {name: string; parentId: number | null}): void {
    this.folderOpSub$ = this.foldersService.createFolder({name: e.name, parentId: e.parentId}).subscribe({
      next: (res) => res && res.success && this.loadFolders(),
      error: (err: unknown) => this.onAdhocError(err),
    });
  }

  /** Rename and move change the folder paths the rows show, so both reload the list too. */
  onRenameFolder(e: {id: number; name: string}): void {
    this.folderOpSub$ = this.foldersService.renameFolder(e.id, e.name).subscribe({
      next: (res) => res && res.success && this.reloadListAndTree(),
      error: (err: unknown) => this.onAdhocError(err),
    });
  }

  onMoveFolder(e: {id: number; parentId: number | null; beforeId: number | null}): void {
    this.folderOpSub$ = this.foldersService.moveFolder(e.id, {parentId: e.parentId, beforeId: e.beforeId}).subscribe({
      next: (res) => res && res.success && this.reloadListAndTree(),
      error: (err: unknown) => this.onAdhocError(err),
    });
  }

  /** Dry run for the counts, the confirm dialog naming them, then the delete (N8). */
  onDeleteFolder(folder: AdhocFolderModel): void {
    this.folderOpSub$ = this.foldersService.deleteFolder(folder.id, true).subscribe({
      next: (dry) => {
        if (!dry || !dry.success || !dry.model) {
          return;
        }
        const data: AdhocFolderDeleteModalData = {
          name: folder.name,
          folderCount: dry.model.folderCount,
          movedTaskCount: dry.model.movedTaskCount,
        };
        this.dialog
          .open(AdhocFolderDeleteModalComponent, {...dialogConfigHelper(this.overlay, data), minWidth: 400})
          .afterClosed()
          .subscribe((confirmed) => {
            if (!confirmed) {
              return;
            }
            this.folderOpSub$ = this.foldersService.deleteFolder(folder.id).subscribe({
              next: (res) => res && res.success && this.reloadListAndTree(),
              error: (err: unknown) => this.onAdhocError(err),
            });
          });
      },
      error: (err: unknown) => this.onAdhocError(err),
    });
  }

  // -----------------------------------------------------------------
  // Task selection, drag and bulk move (W12)
  // -----------------------------------------------------------------

  onSelectionChange(ids: Set<number>): void {
    this.selectedTaskIds = ids;
  }

  clearSelection(): void {
    if (this.selectedTaskIds.size) {
      this.selectedTaskIds = new Set();
    }
  }

  onRowDragStart(ids: number[]): void {
    this.draggedTaskIds = ids;
  }

  onRowDragEnd(): void {
    this.draggedTaskIds = [];
  }

  onTasksDropped(e: {folderId: number | null}): void {
    this.moveTasks(this.draggedTaskIds, e.folderId);
    this.draggedTaskIds = [];
  }

  /** The bulk select: 0 is "Uden mappe". */
  onBulkMove(value: number | null): void {
    this.bulkMoveValue = null;
    if (value == null) {
      return;
    }
    this.moveTasks([...this.selectedTaskIds], value === 0 ? null : value);
  }

  /** A refusal (success false; the toast comes from ApiBaseService) keeps the selection and reloads nothing. */
  private moveTasks(taskIds: number[], folderId: number | null): void {
    if (!taskIds.length) {
      return;
    }
    this.moveTasksSub$ = this.foldersService.moveTasks({taskIds, folderId}).subscribe({
      next: (res) => {
        if (res && res.success) {
          this.selectedTaskIds = new Set();
          this.reloadListAndTree();
        }
      },
      error: (err: unknown) => this.onAdhocError(err),
    });
  }

  private openDrawer(data: AdhocTaskDrawerData): void {
    this.dialog
      .open(AdhocTaskDrawerComponent, {
        ...dialogConfigHelper(this.overlay, data),
        // Right-anchored, full-height drawer (M5 plan decision) - see
        // adhoc-task-drawer.component.scss's `.adhoc-drawer-panel` rules
        // (ViewEncapsulation.None) for the panel-shape half of this.
        position: {top: '0', right: '0'},
        height: '100vh',
        maxHeight: '100vh',
        panelClass: 'adhoc-drawer-panel',
      })
      .afterClosed()
      .subscribe((result: AdhocTaskDrawerCloseResult) => {
        // The drawer's own "Udfør opgave" action (F8) closes with
        // `{action: 'complete', task}` instead of a plain boolean, so the
        // complete modal can be chained on top - satisfies the plan's
        // "triggered from the status cell on open rows AND from the
        // drawer" requirement without the drawer needing to know about
        // AdhocCompleteModalComponent itself.
        if (result && typeof result === 'object' && result.action === 'complete') {
          this.onCompleteTask(result.task);
          return;
        }
        if (result) {
          this.reloadListAndTree();
        }
      });
  }

  openCreateTask(): void {
    this.openDrawer({mode: 'create'});
  }

  // Refetch by id rather than reusing the table row: the row is a snapshot
  // from the last index call, and the drawer submits its photoIds back on
  // save, where ReconcilePhotosAsync soft-deletes by omission - so a stale
  // row would silently wipe any photo added on mobile since that index load
  // (potentially hours ago - Overblik does not poll).
  //
  // This only NARROWS the data-loss window, it does not close it:
  // `task` is captured once, at drawer-open time, and visiblePhotos reads
  // from that snapshot, not a live one - so a photo uploaded from a phone
  // while the drawer sits open is still soft-deleted by omission when this
  // drawer saves. Closing that window is a separate design decision (e.g.
  // having the drawer send its already-tracked `removedPhotoIds` instead of
  // a keep-set, so an omission is no longer read as "delete", or gating the
  // save on a task version) and is not attempted here.
  //
  // A failed fetch silently opens nothing.
  onViewTask(task: AdhocTaskModel): void {
    this.viewTaskSub$ = this.adhocService.getTask(task.id).subscribe((res) => {
      if (res && res.success && res.model) {
        this.openDrawer({mode: 'view', task: res.model});
      }
    });
  }

  onEditTask(task: AdhocTaskModel): void {
    this.editTaskSub$ = this.adhocService.getTask(task.id).subscribe((res) => {
      if (res && res.success && res.model) {
        this.openDrawer({mode: 'edit', task: res.model});
      }
    });
  }

  onCopyTask(task: AdhocTaskModel): void {
    this.dialog
      .open(AdhocCopyModalComponent, dialogConfigHelper(this.overlay, {id: task.id, title: task.title}))
      .afterClosed()
      .subscribe((result) => {
        if (result) {
          // The mockup's copy flow always lands the user in the edit
          // drawer on the freshly-created copy, not back on the table.
          this.openDrawer({mode: 'edit', task: result});
        }
      });
  }

  onDeleteTask(task: AdhocTaskModel): void {
    this.dialog
      .open(AdhocDeleteModalComponent, dialogConfigHelper(this.overlay, {id: task.id, title: task.title}))
      .afterClosed()
      .subscribe((result) => {
        if (result) {
          this.reloadListAndTree();
        }
      });
  }

  /** Arkivér from the row menu (P6), on Udført rows; a refusal (toast from ApiBaseService) reloads nothing. */
  onArchiveTask(task: AdhocTaskModel): void {
    this.archiveTaskSub$ = this.adhocService.archiveTask(task.id).subscribe({
      next: (res) => res && res.success && this.reloadListAndTree(),
      error: (err: unknown) => this.onAdhocError(err),
    });
  }

  onCompleteTask(task: AdhocTaskModel): void {
    this.dialog
      .open(AdhocCompleteModalComponent, dialogConfigHelper(this.overlay, {id: task.id, propertyId: task.propertyId, title: task.title}))
      .afterClosed()
      .subscribe((result) => {
        if (result) {
          this.reloadListAndTree();
        }
      });
  }
}
