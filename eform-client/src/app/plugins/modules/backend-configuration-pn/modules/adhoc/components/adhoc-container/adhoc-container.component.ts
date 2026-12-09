import {Component, ElementRef, OnDestroy, OnInit, QueryList, ViewChildren, inject} from '@angular/core';
import {AutoUnsubscribe} from 'ngx-auto-unsubscribe';
import {ActivatedRoute, Router, RouterOutlet} from '@angular/router';
import {AppMenuStateService} from 'src/app/common/store';
import {PaginationModel} from 'src/app/common/models';
import {Store} from '@ngrx/store';
import {Subscription, skip} from 'rxjs';
import {MatDialog} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {dialogConfigHelper} from 'src/app/common/helpers';
import {AdhocTaskModel} from '../../../../models';
import {AdhocListTab, selectAdhocFilters} from '../../../../state';
import {radioKeyTarget} from '../../adhoc-display.util';
import {BackendConfigurationPnAdhocService} from '../../../../services';
import {AdhocStateService, isAdhocAccessDenied} from '../store';
import {AdhocTaskDrawerComponent, AdhocTaskDrawerCloseResult, AdhocTaskDrawerData} from '../adhoc-task-drawer/adhoc-task-drawer.component';
import {AdhocDeleteModalComponent} from '../adhoc-delete-modal/adhoc-delete-modal.component';
import {AdhocCopyModalComponent} from '../adhoc-copy-modal/adhoc-copy-modal.component';
import {AdhocCompleteModalComponent} from '../adhoc-complete-modal/adhoc-complete-modal.component';
import {AdhocHistoryComponent} from '../adhoc-history/adhoc-history.component';
import {NgIf, NgFor} from '@angular/common';
import {TranslatePipe} from '@ngx-translate/core';
import {MatIcon} from '@angular/material/icon';
import {MatIconButton} from '@angular/material/button';
import {MatCard} from '@angular/material/card';
import {MatTooltip} from '@angular/material/tooltip';
import {EformPaginationComponent} from 'src/app/common/modules/eform-shared/components';
import {AdhocFiltersComponent} from '../adhoc-filters/adhoc-filters.component';
import {AdhocTableComponent} from '../adhoc-table/adhoc-table.component';

export type AdhocViewMode = 'list' | 'history';

/**
 * Top bar + Overblik data orchestration for the "Adhoc overblik" dashboard
 * (M5/F4, extended F5/F7/F8). The Overblik view (toolbar filters + table)
 * is embedded directly in this component's own template (not a routed
 * child - see the routing decision note in adhoc.routing.ts); only
 * Historik is an actual nested route, rendered through the
 * `<router-outlet>` below.
 */
@AutoUnsubscribe()
@Component({
  selector: 'app-adhoc-container',
  imports: [NgIf, NgFor, TranslatePipe, RouterOutlet, MatIcon, MatIconButton, MatCard, MatTooltip, EformPaginationComponent, AdhocFiltersComponent, AdhocTableComponent],
  templateUrl: './adhoc-container.component.html',
  styleUrls: ['./adhoc-container.component.scss'],
})
export class AdhocContainerComponent implements OnInit, OnDestroy {
  private router = inject(Router);
  private route = inject(ActivatedRoute);
  private appMenuStateService = inject(AppMenuStateService);
  private store = inject(Store);
  private dialog = inject(MatDialog);
  private overlay = inject(Overlay);
  private adhocService = inject(BackendConfigurationPnAdhocService);
  public adhocStateService = inject(AdhocStateService);

  // Resolved once in ngOnInit — getTitleByUrl subscribes to the menu store
  // internally without unsubscribing, so calling it from the template would
  // leak one subscription per change-detection tick (same rationale as
  // TaskManagementContainerComponent).
  public pageTitle: string = '';

  tasks: AdhocTaskModel[] = [];
  counts = {toDistribute: 0, open: 0, done: 0, archived: 0};

  /** True while a refresh-button reload is in flight; disables the button (#1379). */
  refreshing = false;

  /** The routed Historik component while it is active, so refresh can reload it. */
  private historyComponent?: AdhocHistoryComponent;

  private selectAdhocFilters$ = this.store.select(selectAdhocFilters);

  /** The two switcher buttons, in `views` order; the arrow keys move focus along them. */
  @ViewChildren('viewOption') viewOptions: QueryList<ElementRef<HTMLButtonElement>>;

  /** The tab buttons, in `tabs` order; the arrow keys move focus along them. */
  @ViewChildren('tabOption') tabOptions: QueryList<ElementRef<HTMLButtonElement>>;

  /** The list's tabs (spec §18 Web 1), left to right. */
  readonly tabs: {tab: AdhocListTab; labelKey: string; icon?: string}[] = [
    {tab: 'toDistribute', labelKey: 'To distribute', icon: 'inbox'},
    {tab: 'open', labelKey: 'Open tasks'},
    {tab: 'done', labelKey: 'Finished tasks'},
    {tab: 'archived', labelKey: 'Archived'},
  ];

  readonly views: {mode: AdhocViewMode; label: string}[] = [
    {mode: 'list', label: 'Overview'},
    {mode: 'history', label: 'History'},
  ];

  titleSub$: Subscription;
  filtersSub$: Subscription;
  getTasksSub$: Subscription;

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
    this.filtersSub$ = this.selectAdhocFilters$.pipe(skip(1)).subscribe(() => this.updateTable());

    this.adhocStateService.resetReferenceData();
    this.loadReferenceDataSub$ = this.adhocStateService.loadProperties().subscribe({
      error: (err: unknown) => this.onAdhocError(err),
    });
    this.adhocStateService.loadTags().subscribe({error: (err: unknown) => this.onAdhocError(err)});

    this.updateTable();
  }

  ngOnDestroy(): void {
  }

  // `route.snapshot` is replaced on every navigation (including browser
  // back/forward), so both getters follow the URL without a router-events
  // subscription.
  get isHistoryView(): boolean {
    return this.route.snapshot.firstChild?.routeConfig?.path === 'history';
  }

  get viewMode(): AdhocViewMode {
    return this.isHistoryView ? 'history' : 'list';
  }

  onViewModeChange(mode: AdhocViewMode): void {
    // Re-selecting the checked option is a no-op (as the old toggle group,
    // which fired no change event for it).
    if (mode === this.viewMode) {
      return;
    }
    this.router.navigate(mode === 'history' ? ['history'] : ['./'], {relativeTo: this.route});
  }

  /**
   * Radiogroup keyboard behaviour (as the compliance report's switcher):
   * ArrowRight/Down checks the next option, ArrowLeft/Up the previous one,
   * wrapping at both ends, Home/End the first/last. Checking navigates, as a
   * click does, and focus follows the checked option.
   */
  onViewKeydown(event: KeyboardEvent, index: number): void {
    const next = radioKeyTarget(event.key, index, this.views.length);
    if (next == null) {
      return;
    }
    event.preventDefault();
    this.onViewModeChange(this.views[next].mode);
    this.viewOptions?.get(next)?.nativeElement.focus();
  }

  onTabSelect(tab: AdhocListTab): void {
    if (tab === this.activeTab) {
      return;
    }
    this.adhocStateService.selectTab(tab);
  }

  /** Tablist keyboard behaviour: arrows, Home and End select a tab and move focus to it (roving tabindex). */
  onTabKeydown(event: KeyboardEvent, index: number): void {
    const next = radioKeyTarget(event.key, index, this.tabs.length);
    if (next == null) {
      return;
    }
    event.preventDefault();
    this.onTabSelect(this.tabs[next].tab);
    this.tabOptions?.get(next)?.nativeElement.focus();
  }

  tabCount(tab: AdhocListTab): number {
    return this.counts[tab] ?? 0;
  }

  /**
   * Refresh button (#1379): re-fetches the active view with its current
   * filters, pagination and status tab - Overblik through `updateTable()`
   * (which also refreshes the status counts), Historik through the routed
   * component's own `updateTable()`. Ignored while a refresh is in flight.
   */
  refresh(): void {
    if (this.refreshing) {
      return;
    }
    const reload = this.isHistoryView ? this.historyComponent?.updateTable() : this.updateTable();
    if (!reload) {
      return;
    }
    this.refreshing = true;
    // Runs on completion, error or unsubscribe - and immediately when the
    // request already finished synchronously.
    reload.add(() => (this.refreshing = false));
  }

  onOutletActivate(component: unknown): void {
    this.historyComponent = component instanceof AdhocHistoryComponent ? component : undefined;
  }

  onOutletDeactivate(): void {
    this.historyComponent = undefined;
  }

  /** A 403 shows the no-access state; any other failure was already shown by HttpErrorInterceptor. */
  private onAdhocError(err: unknown): void {
    if (isAdhocAccessDenied(err)) {
      this.adhocStateService.accessDenied = true;
    }
  }

  updateTable(): Subscription {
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
    this.adhocStateService.changePage(pagination);
    this.updateTable();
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
          this.updateTable();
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
  // Mirrors AdhocHistoryComponent.onRowClick, including its silent no-open
  // on a failed fetch.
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
          this.updateTable();
        }
      });
  }

  onCompleteTask(task: AdhocTaskModel): void {
    this.dialog
      .open(AdhocCompleteModalComponent, dialogConfigHelper(this.overlay, {id: task.id, propertyId: task.propertyId, title: task.title}))
      .afterClosed()
      .subscribe((result) => {
        if (result) {
          this.updateTable();
        }
      });
  }
}
