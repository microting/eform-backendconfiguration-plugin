import {Component, ElementRef, OnDestroy, OnInit, QueryList, ViewChild, ViewChildren, inject} from '@angular/core';
import {AutoUnsubscribe} from 'ngx-auto-unsubscribe';
import {ActivatedRoute, Router, RouterOutlet} from '@angular/router';
import {AppMenuStateService} from 'src/app/common/store';
import {OperationDataResult, PaginationModel} from 'src/app/common/models';
import {Store} from '@ngrx/store';
import {Subject, Subscription, catchError, forkJoin, fromEvent, of, skip, takeUntil} from 'rxjs';
import {MatDialog} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {dialogConfigHelper} from 'src/app/common/helpers';
import {
  AdhocFolderModel,
  AdhocFolderSummaryModel,
  AdhocKpisModel,
  AdhocMeModel,
  AdhocTaskIndexResultModel,
  AdhocTaskModel,
} from '../../../../models';
import {AdhocListTab, selectAdhocFilters} from '../../../../state';
import {radioKeyTarget} from '../../adhoc-display.util';
import {BackendConfigurationPnAdhocFoldersService, BackendConfigurationPnAdhocService} from '../../../../services';
import {
  AdhocFolderSelection,
  AdhocFolderTreeComponent,
} from '../../../../components/adhoc-folder-tree/adhoc-folder-tree.component';
import {adhocFolderOptions} from '../../../../components/adhoc-folder-tree/adhoc-folder-tree.util';
import {AdhocFolderDeleteModalComponent, AdhocFolderDeleteModalData} from '../adhoc-folder-delete-modal/adhoc-folder-delete-modal.component';
import {AdhocStateService, isAdhocAccessDenied, isAdhocLeaderRole} from '../store';
import {AdhocPanelMode, AdhocTaskPanelComponent} from '../adhoc-task-panel/adhoc-task-panel.component';
import {AdhocLeaveService} from '../../adhoc-leave.guard';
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
import {AdhocKpiState, AdhocKpiTilesComponent} from '../adhoc-kpi-tiles/adhoc-kpi-tiles.component';
import {AdhocLiveService} from '../../services/adhoc-live.service';
import {ADHOC_SAFETY_POLL_MS, AdhocLiveRefresh, AdhocPanelChange} from '../../services/adhoc-live-refresh';
import {adhocLivePropertyIds} from './live-property-ids';

type AdhocIndexResult = OperationDataResult<AdhocTaskIndexResultModel>;
type AdhocFoldersAnswer = [OperationDataResult<AdhocFolderModel[]>, OperationDataResult<AdhocFolderSummaryModel>];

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
  imports: [NgIf, NgFor, FormsModule, TranslatePipe, RouterOutlet, MatIcon, MatIconButton, MatCard, MatTooltip, MtxSelect, MtxSelectOptionTemplate, EformPaginationComponent, AdhocFiltersComponent, AdhocTableComponent, AdhocFolderTreeComponent, AdhocPeriodFilterComponent, AdhocTaskPanelComponent, AdhocKpiTilesComponent],
  templateUrl: './adhoc-container.component.html',
  // One live hub connection per page: it ends with the component.
  providers: [AdhocLiveService],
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
  private leaveService = inject(AdhocLeaveService);
  private live = inject(AdhocLiveService);

  /** Live hints, tab focus and polls reload the page quietly (phase 3). Created in ngOnInit, so no timer before it. */
  liveRefresh?: AdhocLiveRefresh;
  private me: AdhocMeModel | null = null;
  /** `me.liveSync`: only this decides whether the page follows the live hub (a successful join is no proof). */
  private liveSyncOn = false;
  private readonly destroy$ = new Subject<void>();
  /** A changed/removed hint arrived since the last KPI load: the next quiet reload reloads the tiles too. */
  private kpiHintOwed = false;
  /** When the last KPI load started (`Date.now()`); a quiet reload without a hint reloads them at most every 5 min. */
  private kpisLoadedAt = Number.NEGATIVE_INFINITY;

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
  /** The KPI tiles (WS-U): leaders only, the server's ReadKpis rule. Null until the first answer. */
  kpis: AdhocKpisModel | null = null;
  kpiState: AdhocKpiState = 'loading';
  /** The property the shown numbers belong to (null = all); undefined before the first load. */
  private kpisPropertyId: number | null | undefined = undefined;
  /** Page-local selection (N10): cleared on any page, tab, filter or folder change. */
  selectedTaskIds = new Set<number>();
  /** The rows a running row drag carries (set on dragstart, read on the tree's drop). */
  draggedTaskIds: number[] = [];
  bulkMoveValue: number | null = null;

  /** "Uden mappe" first (value 0), then the folders; rebuilt with the folders so ng-select keeps one reference. */
  bulkMoveItems: {id: number; label: string; depth: number}[] = [];

  /** The side panel (O1): which task, or create mode; null = closed. */
  panel: {mode: AdhocPanelMode; taskId: number | null} | null = null;
  @ViewChild(AdhocTaskPanelComponent) panelRef?: AdhocTaskPanelComponent;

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
  kpisSub$: Subscription;

  /**
   * The server answered 403: with AdhocAccessEnforced on, a user without any Adhoc role (no adhoc_enable, Leder site
   * or property) is refused. The page shows "Ingen adgang til Adhoc" instead of the table; the session stays.
   */
  get accessDenied(): boolean {
    return this.adhocStateService.accessDenied === true;
  }
  loadReferenceDataSub$: Subscription;

  get activeTab(): AdhocListTab {
    return this.adhocStateService.currentFilters?.tab ?? 'open';
  }

  get pagination() {
    return this.adhocStateService.currentPagination;
  }

  /** The page's "may I leave?" check for the route guard (registered while the page lives). */
  private readonly leaveCheck = () => this.canLeave();

  ngOnInit(): void {
    this.leaveService.register(this.leaveCheck);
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
      this.followShownProperties();
    });

    this.adhocStateService.resetReferenceData();
    this.startLiveRefresh();
    this.meSub$ = this.adhocStateService.getMe().subscribe({
      next: (me) => {
        this.me = me;
        this.liveSyncOn = me?.liveSync === true;
        this.followShownProperties();
        this.isLeader = isAdhocLeaderRole(me);
        this.leaveRulesUnlessLeader();
        // The first list load ran before the role was known.
        this.loadKpis();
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
    this.openLinkedTask();
  }

  ngOnDestroy(): void {
    this.leaveService.unregister(this.leaveCheck);
    this.liveRefresh?.dispose();
    this.destroy$.next();
    this.destroy$.complete();
  }

  // -----------------------------------------------------------------
  // Live sync (phase 3): hints, tab focus and polls reload the page quietly
  // -----------------------------------------------------------------

  private startLiveRefresh(): void {
    const refresh = new AdhocLiveRefresh({
      reloadList: () => this.reloadQuietly(),
      refreshPanel: (change) => this.refreshPanel(change),
      isBusy: () => this.isBusy(),
      isLive: () => this.live.isLive,
    });
    this.liveRefresh = refresh;
    this.live.hints$.pipe(takeUntil(this.destroy$)).subscribe((hint) => {
      if (hint.kind === 'changed' || hint.kind === 'removed') {
        this.kpiHintOwed = true;
        refresh.hint(hint.taskIds, hint.kind);
      } else {
        refresh.requestReload();
      }
    });
    this.live.liveChanged$.pipe(takeUntil(this.destroy$)).subscribe(() => refresh.liveChanged());
    fromEvent(document, 'visibilitychange').pipe(takeUntil(this.destroy$)).subscribe(() => refresh.visibilityChanged());
    this.dialog.afterAllClosed.pipe(takeUntil(this.destroy$)).subscribe(() => refresh.settle());
  }

  /** Follows the properties on screen, or none while live sync is off (the page then polls). */
  private followShownProperties(): void {
    this.live.follow(this.liveSyncOn
      ? adhocLivePropertyIds(this.adhocStateService.currentFilters?.propertyId ?? null, this.me?.propertyIds ?? [])
      : []);
  }

  /**
   * A background reload now would fight the user or a load in flight, or nobody sees the list (Regler is shown); it
   * waits for `settle()`.
   */
  private isBusy(): boolean {
    return this.accessDenied
      || this.isRulesView
      || this.draggedTaskIds.length > 0
      || this.dialog.openDialogs.length > 0
      || (!!this.getTasksSub$ && !this.getTasksSub$.closed);
  }

  /**
   * Reloads the list, the folder tree and the KPI tiles without loader or toast. It shares `getTasksSub$` with
   * `updateTable`, so the newest load wins either way. Any failure keeps what is on screen and never shows the
   * no-access state.
   */
  reloadQuietly(): void {
    if (this.accessDenied) {
      return;
    }
    this.getTasksSub$?.unsubscribe();
    this.getTasksSub$ = this.adhocStateService.getTasksQuiet().pipe(catchError(() => of(null))).subscribe((data) => {
      if (this.applyIndex(data)) {
        const listed = new Set(this.tasks.map((t) => t.id));
        const kept = [...this.selectedTaskIds].filter((id) => listed.has(id));
        if (kept.length !== this.selectedTaskIds.size) {
          this.selectedTaskIds = new Set(kept);
        }
      }
    });
    // A hint held while this ran is not stranded.
    this.getTasksSub$.add(() => this.liveRefresh?.settle());
    // The newest folder answer wins: an older one still on its way must not overwrite it.
    this.foldersSub$?.unsubscribe();
    this.foldersSub$ = forkJoin([this.foldersService.getFoldersQuiet(), this.foldersService.getFolderSummaryQuiet()])
      .pipe(catchError(() => of(null)))
      .subscribe((answer) => answer && this.applyFolders(answer));
    this.loadKpis({background: true});
  }

  /** The open task's panel follows a hint for it; create mode never does. */
  private refreshPanel(change: AdhocPanelChange): void {
    const panel = this.panel;
    if (panel?.mode === 'edit' && panel.taskId != null && change.taskIds.has(panel.taskId)) {
      this.panelRef?.refreshFromLive(change.removedIds.has(panel.taskId));
    }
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
    // Background reloads held while Regler was shown run once the list is back.
    this.liveRefresh?.settle();
  }

  /** A 403 shows the no-access state; any other failure was already shown by HttpErrorInterceptor. */
  private onAdhocError(err: unknown): void {
    this.adhocStateService.markAccessDenied(err);
  }

  updateTable(): Subscription {
    this.liveRefresh?.loadStarted();
    // The newest request wins: an older reply must not overwrite the list after a quick filter or page change.
    this.getTasksSub$?.unsubscribe();
    this.getTasksSub$ = this.adhocStateService.getTasks().subscribe({
      next: (data) => this.applyIndex(data),
      // HttpErrorInterceptor already shows other failures to the user; handled here
      // so they do not also reach RxJS's unhandled-error path.
      error: (err: unknown) => this.onAdhocError(err),
    });
    // Runs on completion, error or unsubscribe: a live reload held meanwhile runs now.
    this.getTasksSub$.add(() => this.liveRefresh?.settle());
    this.loadKpis();
    return this.getTasksSub$;
  }

  /** Shows a successful index answer's rows and tab counts; true when it did. */
  private applyIndex(data: AdhocIndexResult | null | undefined): boolean {
    if (!(data && data.success && data.model)) {
      return false;
    }
    this.tasks = data.model.entities;
    this.counts = {
      toDistribute: data.model.toDistributeCount ?? 0,
      open: data.model.openCount,
      done: data.model.completedCount,
      archived: data.model.archivedCount,
    };
    return true;
  }

  /**
   * Reloads the KPI tiles with the list (U8). The newest request wins: an older reply must not overwrite the tiles
   * after a quick filter change. Only leaders ask: the server refuses everyone else. A 403 here means the chosen
   * property is outside the leader's scope, so it shows the tiles' neutral state and never the page's no-access state;
   * any other failure, or a call that ends without an answer, shows the error line. The list is never touched.
   *
   * `background` (a live reload) keeps the shown numbers and state while it runs, changes nothing on failure, and
   * leaves a load already in flight alone. It only asks after a changed/removed hint, or when the last KPI load is at
   * least 5 min old, so the 30-s poll and focus reloads do not load the KPIs every time.
   */
  loadKpis(options: {background?: boolean} = {}): void {
    if (!this.isLeader) {
      return;
    }
    if (options.background) {
      this.loadKpisInBackground();
      return;
    }
    // Another property's numbers are never shown while the new ones load; a reload of the same property keeps them.
    const propertyId = this.adhocStateService.currentFilters?.propertyId ?? null;
    if (propertyId !== this.kpisPropertyId) {
      this.kpis = null;
      this.kpisPropertyId = propertyId;
    }
    this.kpisSub$?.unsubscribe();
    this.kpiState = 'loading';
    this.markKpisLoaded();
    let answered = false;
    this.kpisSub$ = this.adhocStateService.getKpis().subscribe({
      next: (res) => {
        answered = true;
        if (res?.success && res.model) {
          this.kpis = res.model;
          this.kpiState = 'ready';
        } else {
          this.showKpiFailure('error');
        }
      },
      error: (err: unknown) => this.showKpiFailure(isAdhocAccessDenied(err) ? 'noScope' : 'error'),
      complete: () => {
        if (!answered) {
          this.showKpiFailure('error');
        }
      },
    });
  }

  private loadKpisInBackground(): void {
    const due = this.kpiHintOwed || Date.now() - this.kpisLoadedAt >= ADHOC_SAFETY_POLL_MS;
    if (!due || (this.kpisSub$ && !this.kpisSub$.closed)) {
      return;
    }
    this.markKpisLoaded();
    this.kpisSub$ = this.adhocStateService.getKpisQuiet().pipe(catchError(() => of(null))).subscribe((res) => {
      if (res?.success && res.model) {
        this.kpis = res.model;
        this.kpiState = 'ready';
      }
    });
  }

  private markKpisLoaded(): void {
    this.kpiHintOwed = false;
    this.kpisLoadedAt = Date.now();
  }

  /** Drops the old numbers, so the next load does not show stale figures while it runs. */
  private showKpiFailure(state: 'error' | 'noScope'): void {
    this.kpis = null;
    this.kpiState = state;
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
      next: (answer) => this.applyFolders(answer),
      error: (err: unknown) => this.onAdhocError(err),
    });
    return this.foldersSub$;
  }

  private applyFolders([foldersRes, summaryRes]: AdhocFoldersAnswer): void {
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
    this.liveRefresh?.settle();
  }

  onTasksDropped(e: {folderId: number | null}): void {
    this.moveTasks(this.draggedTaskIds, e.folderId);
    this.draggedTaskIds = [];
    this.liveRefresh?.settle();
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

  // -----------------------------------------------------------------
  // Side panel (Web 2-4)
  // -----------------------------------------------------------------

  /** Opens the panel on a task; with unsaved work in the open panel it asks "Kassér ændringer?" first (O4). */
  openPanel(taskId: number): void {
    if (this.panel?.mode === 'edit' && this.panel.taskId === taskId) {
      return;
    }
    this.switchPanel({mode: 'edit', taskId});
  }

  /**
   * "Åbn i Adhoc" (Compliance (ny) › Status) links here with ?task=<id>: that task's panel opens once, on arrival.
   * Without a valid id nothing happens, so the page is unchanged for every other way in.
   */
  private openLinkedTask(): void {
    const raw = this.route.snapshot.queryParamMap?.get('task');
    const taskId = raw != null && /^\d+$/.test(raw) ? Number(raw) : 0;
    if (taskId > 0) {
      this.openPanel(taskId);
    }
  }

  openCreateTask(): void {
    if (this.panel?.mode === 'create') {
      return;
    }
    this.switchPanel({mode: 'create', taskId: null});
  }

  private switchPanel(next: {mode: AdhocPanelMode; taskId: number | null}): void {
    if (this.panelRef) {
      this.panelRef.requestLeave(() => (this.panel = next));
      return;
    }
    this.panel = next;
  }

  /**
   * For the route's CanDeactivate guard: true when nothing would be lost; otherwise the panel asks
   * "Kassér ændringer?" and the answer resolves the promise (Kassér = leave, Annullér = stay).
   */
  canLeave(): boolean | Promise<boolean> {
    const panel = this.panelRef;
    if (!panel?.hasUnsavedWork) {
      return true;
    }
    return new Promise<boolean>((resolve) => panel.requestLeave(() => resolve(true), () => resolve(false)));
  }

  onViewTask(task: AdhocTaskModel): void {
    this.openPanel(task.id);
  }

  /** Focus goes back to the row the panel showed, else to "Ny opgave". */
  onPanelClosed(): void {
    const taskId = this.panel?.taskId ?? null;
    this.panel = null;
    queueMicrotask(() => {
      const row = taskId != null ? document.querySelector<HTMLElement>(`tr[data-task-id="${taskId}"]`) : null;
      (row ?? document.getElementById('backend-configuration-pn-adhoc-new-task'))?.focus();
    });
  }

  onPanelChanged(): void {
    this.reloadListAndTree();
  }
}
