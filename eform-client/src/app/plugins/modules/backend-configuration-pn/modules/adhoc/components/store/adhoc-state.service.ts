import {HttpErrorResponse} from '@angular/common/http';
import {Injectable} from '@angular/core';
import {Store} from '@ngrx/store';
import {Observable, of} from 'rxjs';
import {catchError, map, shareReplay, switchMap, tap} from 'rxjs/operators';
import {updateTableSort} from 'src/app/common/helpers';
import {CommonPaginationState, OperationDataResult, PaginationModel} from 'src/app/common/models';
import {BackendConfigurationPnAdhocService} from '../../../../services';
import {
  AdhocAreaModel,
  AdhocGroupModel,
  AdhocKpisModel,
  AdhocMeModel,
  AdhocPropertyModel,
  AdhocTagModel,
  AdhocTaskFiltersModel,
  AdhocTaskIndexResultModel,
  AdhocWorkerModel,
} from '../../../../models';
import {
  ADHOC_TAB_TO_WIRE,
  AdhocFiltrationModel,
  AdhocListTab,
  adhocUpdateFilters,
  adhocUpdatePagination,
  selectAdhocFilters,
  selectAdhocPagination,
} from '../../../../state';
import {ADHOC_DEFAULT_TIME_ZONE, AdhocPeriodValue, adhocPeriodRange, adhocTodayIn} from '../../adhoc-period.util';
import {adhocKpiRange} from '../../adhoc-kpi.util';

/** The list's default order (spec §18), restored on every tab change. */
const SMART_SORT = 'smart';

/**
 * State facade for the "Adhoc overblik" dashboard (M5/F5) - per
 * `TaskManagementStateService`/`PlanningsStateService`: subscribes to the
 * `adhocState` slice's selectors, composes the wire-level
 * `AdhocTaskFiltersModel` from the current UI filters + pagination, and
 * exposes the sort/page/filter/column mutators the table + filters + panel
 * components call.
 *
 * Also owns the reference-data caches (M5/F5 deviation from the plan's F1
 * projection: `AdhocTaskModel` carries ids only - no
 * propertyName/areaName/createdByName/tag or worker names) - the table and
 * panel resolve display names from `properties`/`tags`
 * (loaded once, global) and `getAreasForProperty`/`getWorkersForProperty`
 * (loaded lazily per property id, cached for the container's lifetime -
 * cleared via `resetReferenceData()` when the container initializes so a
 * fresh dashboard visit never serves stale data from an earlier session).
 */
/**
 * True for the 403 AdhocAccessFilter answers when AdhocAccessEnforced is on and the user has no Adhoc role. Every
 * Adhoc request gets it, so any of them may be the first to report it.
 */
export function isAdhocAccessDenied(err: unknown): boolean {
  return err instanceof HttpErrorResponse && err.status === 403;
}

/**
 * The roles that may switch the Adhoc rules and manage folders (server `IsLeaderAnywhere`: Leader, WebAdhoc, Owner).
 * With AdhocAccessEnforced off every web user is "owner". False while `me` is unknown or refused.
 */
export function isAdhocLeaderRole(me: AdhocMeModel | null | undefined): boolean {
  return !!me && (me.role === 'owner' || me.role === 'adhoc' || me.role === 'leader');
}

@Injectable({providedIn: 'root'})
export class AdhocStateService {
  private selectAdhocFilters$ = this.store.select(selectAdhocFilters);
  private selectAdhocPagination$ = this.store.select(selectAdhocPagination);

  currentFilters: AdhocFiltrationModel;
  currentPagination: CommonPaginationState;

  properties: AdhocPropertyModel[] = [];
  tags: AdhocTagModel[] = [];
  /** Set by whichever Adhoc request first gets the 403 (see isAdhocAccessDenied); the container shows the empty state. */
  accessDenied = false;
  /** The tenant's IANA zone from `me` (spec §8): the period filter's "today" is the tenant's day, not the browser's. */
  tenantTimeZone = ADHOC_DEFAULT_TIME_ZONE;
  /** The clock "today" is read from; replaceable in tests. */
  now: () => Date = () => new Date();
  private areasByProperty = new Map<number, AdhocAreaModel[]>();
  private workersByProperty = new Map<number, AdhocWorkerModel[]>();
  private groupsByProperty = new Map<number, AdhocGroupModel[]>();
  private allWorkers$: Observable<AdhocWorkerModel[]> | null = null;
  private me$: Observable<AdhocMeModel | null> | null = null;

  constructor(
    private store: Store,
    private service: BackendConfigurationPnAdhocService,
  ) {
    this.selectAdhocFilters$.subscribe((x) => (this.currentFilters = x));
    this.selectAdhocPagination$.subscribe((x) => (this.currentPagination = x));
  }

  // -----------------------------------------------------------------
  // Reference data (properties/tags global, areas/workers per property)
  // -----------------------------------------------------------------

  /** A 403 from any Adhoc request shows the page's no-access state; true when `err` was that 403. */
  markAccessDenied(err: unknown): boolean {
    const denied = isAdhocAccessDenied(err);
    if (denied) {
      this.accessDenied = true;
    }
    return denied;
  }

  resetReferenceData(): void {
    this.accessDenied = false;
    this.tenantTimeZone = ADHOC_DEFAULT_TIME_ZONE;
    this.properties = [];
    this.tags = [];
    this.areasByProperty.clear();
    this.workersByProperty.clear();
    this.groupsByProperty.clear();
    this.allWorkers$ = null;
    this.me$ = null;
  }

  /** GET adhoc/me, fetched once and shared (the task's event list needs the viewer, the period filter the tenant zone). Null when refused. */
  getMe(): Observable<AdhocMeModel | null> {
    if (!this.me$) {
      this.me$ = this.service.getMe().pipe(
        map((res) => (res && res.success && res.model) || null),
        tap((me) => (this.tenantTimeZone = me?.timeZone || ADHOC_DEFAULT_TIME_ZONE)),
        shareReplay(1)
      );
    }
    return this.me$;
  }

  loadProperties(): Observable<AdhocPropertyModel[]> {
    return this.service.getProperties().pipe(
      map((res) => (res && res.success && res.model) || []),
      tap((model) => (this.properties = model))
    );
  }

  loadTags(): Observable<AdhocTagModel[]> {
    return this.service.getTags().pipe(
      map((res) => (res && res.success && res.model) || []),
      tap((model) => (this.tags = model))
    );
  }

  getAreasForProperty(propertyId: number): Observable<AdhocAreaModel[]> {
    const cached = this.areasByProperty.get(propertyId);
    if (cached) {
      return of(cached);
    }
    return this.service.getAreas(propertyId).pipe(
      map((res) => (res && res.success && res.model) || []),
      tap((model) => this.areasByProperty.set(propertyId, model))
    );
  }

  getWorkersForProperty(propertyId: number): Observable<AdhocWorkerModel[]> {
    const cached = this.workersByProperty.get(propertyId);
    if (cached) {
      return of(cached);
    }
    return this.service.getWorkers(propertyId).pipe(
      map((res) => (res && res.success && res.model) || []),
      tap((model) => this.workersByProperty.set(propertyId, model))
    );
  }

  /** Worker groups of the property, cached like the workers; [] on a failure (not cached, so a retry can work). */
  getGroupsForProperty(propertyId: number): Observable<AdhocGroupModel[]> {
    const cached = this.groupsByProperty.get(propertyId);
    if (cached) {
      return of(cached);
    }
    return this.service.getGroups(propertyId).pipe(
      map((res) => (res && res.success && res.model) || null),
      tap((model) => model && this.groupsByProperty.set(propertyId, model)),
      map((model) => model || []),
      catchError(() => of([] as AdhocGroupModel[]))
    );
  }

  /** Workers of every property the caller can see (the list's "Tildelt" filter); fetched once until reset. */
  getAllWorkers(): Observable<AdhocWorkerModel[]> {
    if (!this.allWorkers$) {
      this.allWorkers$ = this.service.getWorkers(null).pipe(
        map((res) => (res && res.success && res.model) || []),
        shareReplay(1)
      );
    }
    return this.allWorkers$;
  }

  /** Synchronous read of whatever `getAreasForProperty` has already cached (empty until loaded). */
  getCachedAreas(propertyId: number | null | undefined): AdhocAreaModel[] {
    if (propertyId == null) {
      return [];
    }
    return this.areasByProperty.get(propertyId) ?? [];
  }

  /** Synchronous read of whatever `getWorkersForProperty` has already cached (empty until loaded). */
  getCachedWorkers(propertyId: number | null | undefined): AdhocWorkerModel[] {
    if (propertyId == null) {
      return [];
    }
    return this.workersByProperty.get(propertyId) ?? [];
  }

  // -----------------------------------------------------------------
  // Area mutations (area-management spec 2026-07-30). Each one ACTIVELY
  // refreshes the property's cache entry: adhoc-filters and the task
  // panel hold one-shot-subscribed copies, so invalidate-only would
  // leave stale dropdowns (spec, Angular design).
  // -----------------------------------------------------------------

  /**
   * Only overwrites the cache when the create actually succeeded - unlike
   * `refreshAreas`, this maps a raw create response, so a `success: false`
   * reply must not poison the cache with `[]` (mirrors renameArea/deleteArea,
   * which never write a failure result into the cache either).
   */
  createAreas(propertyId: number, names: string[]): Observable<AdhocAreaModel[]> {
    return this.service.createAreas(propertyId, names).pipe(
      map((res) => (res && res.success && res.model) || null),
      tap((areas) => {
        if (areas) {
          this.areasByProperty.set(propertyId, areas);
        }
      }),
      map((areas) => areas || [])
    );
  }

  renameArea(propertyId: number, areaId: number, name: string): Observable<boolean> {
    return this.service.renameArea(areaId, name).pipe(
      map((res) => !!(res && res.success)),
      switchMap((success) => this.refreshAreas(propertyId).pipe(map(() => success)))
    );
  }

  deleteArea(propertyId: number, areaId: number): Observable<boolean> {
    return this.service.deleteArea(areaId).pipe(
      map((res) => !!(res && res.success)),
      switchMap((success) => this.refreshAreas(propertyId).pipe(map(() => success)))
    );
  }

  /** Unconditional re-fetch that overwrites the cache entry (unlike `getAreasForProperty`, which returns the cache when present). */
  private refreshAreas(propertyId: number): Observable<AdhocAreaModel[]> {
    return this.service.getAreas(propertyId).pipe(
      map((res) => (res && res.success && res.model) || []),
      tap((areas) => this.areasByProperty.set(propertyId, areas))
    );
  }

  // -----------------------------------------------------------------
  // Tasks
  // -----------------------------------------------------------------

  getTasks(): Observable<OperationDataResult<AdhocTaskIndexResultModel>> {
    return this.service.getTasks(this.buildFiltersModel()).pipe(tap((res) => this.dispatchTotal(res)));
  }

  /** Background reload: same filters and total dispatch as `getTasks`, but no page loader and no toast. */
  getTasksQuiet(): Observable<OperationDataResult<AdhocTaskIndexResultModel>> {
    return this.service.getTasksQuiet(this.buildFiltersModel()).pipe(tap((res) => this.dispatchTotal(res)));
  }

  /**
   * Propagate the fetched total into the pagination slice - the container binds `[pagination]` (including `total`)
   * straight into eform-pagination, so without this dispatch `[length]` stays 0 and pages past 1 are unreachable.
   */
  private dispatchTotal(res: OperationDataResult<AdhocTaskIndexResultModel>): void {
    if (res && res.success && res.model) {
      this.store.dispatch(adhocUpdatePagination({...this.currentPagination, total: res.model.total}));
    }
  }

  /** The KPI tiles (WS-U U3/U4): 8 ISO weeks up to the tenant's today, scoped by the list's property filter only. */
  getKpis(): Observable<OperationDataResult<AdhocKpisModel>> {
    return this.service.getKpis(this.kpiQuery());
  }

  /** The same query for a background reload (BACKGROUND_CHECK: it never signs anyone out). */
  getKpisQuiet(): Observable<OperationDataResult<AdhocKpisModel>> {
    return this.service.getKpisQuiet(this.kpiQuery());
  }

  private kpiQuery() {
    return {...adhocKpiRange(this.today), propertyId: this.currentFilters?.propertyId ?? null};
  }

  /** The tenant's calendar day now (`yyyy-MM-dd`). */
  get today(): string {
    return adhocTodayIn(this.tenantTimeZone, this.now());
  }

  private buildFiltersModel(): AdhocTaskFiltersModel {
    const f = this.currentFilters;
    const p = this.currentPagination;
    // The period applies to Udførte and Arkiverede only; the server ignores it elsewhere, so send null there.
    const range = f.tab === 'done' || f.tab === 'archived'
      ? adhocPeriodRange({period: f.period, periodFrom: f.periodFrom, periodTo: f.periodTo}, this.today)
      : null;
    return {
      propertyId: f.propertyId,
      areaId: f.areaId,
      // The tabs replace the legacy status filter: always send `tab`, never `status`.
      status: null,
      tab: ADHOC_TAB_TO_WIRE[f.tab],
      folderId: f.folderId,
      includeSubfolders: true,
      noFolder: f.noFolder,
      assigneeSiteId: f.assigneeSiteId,
      assigneeGroupId: f.assigneeGroupId,
      tagIds: [...f.tagIds],
      tagsMatchAll: f.tagLogic === 'and',
      completedFrom: range?.from ?? null,
      completedTo: range?.to ?? null,
      searchText: f.search || null,
      pageNumber: p.pageIndex + 1,
      pageSize: p.pageSize,
      sortColumn: p.sort,
      sortAscending: !p.isSortDsc,
    };
  }

  onSortTable(sort: string): void {
    const localPageSettings = updateTableSort(sort, this.currentPagination.sort, this.currentPagination.isSortDsc);
    this.store.dispatch(
      adhocUpdatePagination({
        ...this.currentPagination,
        ...localPageSettings,
        pageIndex: 0,
        offset: 0,
      })
    );
  }

  changePage(pagination: PaginationModel): void {
    const pageIndex = pagination.pageSize > 0 ? Math.floor(pagination.offset / pagination.pageSize) : 0;
    this.store.dispatch(
      adhocUpdatePagination({
        ...this.currentPagination,
        ...pagination,
        pageIndex,
      })
    );
  }

  updateFilters(partial: Partial<AdhocFiltrationModel>): void {
    const merged: AdhocFiltrationModel = {...this.currentFilters, ...partial};
    if (JSON.stringify(merged) === JSON.stringify(this.currentFilters)) {
      return;
    }
    this.store.dispatch(adhocUpdateFilters(merged));
    // A filter change can shrink `total` out from under the current page -
    // always snap back to page 1 (mirrors the plannings/task-management
    // facades' own re-fetch-from-page-1-on-filter-change behavior).
    this.store.dispatch(
      adhocUpdatePagination({
        ...this.currentPagination,
        pageIndex: 0,
        offset: 0,
      })
    );
  }

  /** Switches tab; the order goes back to the smart sort and the list to page 1. */
  selectTab(tab: AdhocListTab): void {
    this.store.dispatch(adhocUpdateFilters({...this.currentFilters, tab}));
    this.store.dispatch(
      adhocUpdatePagination({
        ...this.currentPagination,
        sort: SMART_SORT,
        isSortDsc: false,
        pageIndex: 0,
        offset: 0,
      })
    );
  }

  /** Udførte/Arkiverede period chips and dates; like every filter change, back to page 1. */
  selectPeriod(value: AdhocPeriodValue): void {
    this.updateFilters({period: value.period, periodFrom: value.periodFrom, periodTo: value.periodTo});
  }

  /** Folder pane selection: a folder (with its subfolders), "Uden mappe", or neither = "Alle opgaver". */
  selectFolder(sel: {folderId: number | null; noFolder: boolean}): void {
    this.updateFilters({folderId: sel.noFolder ? null : sel.folderId, noFolder: sel.noFolder});
  }
}
