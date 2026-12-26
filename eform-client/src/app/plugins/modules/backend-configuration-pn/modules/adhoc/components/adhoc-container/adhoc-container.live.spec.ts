import {describe, it, expect, beforeEach, afterEach, vi} from 'vitest';
// The real component graph reaches host eform-cases -> ng-gallery, which throws under the Angular test builder; the
// gallery is not under test, so stub the package (as adhoc-container.component.spec.ts does).
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));
import {BehaviorSubject, of, Subject, throwError} from 'rxjs';
import {HttpErrorResponse} from '@angular/common/http';
import {TestBed} from '@angular/core/testing';
import {TranslateModule} from '@ngx-translate/core';
import {ActivatedRoute, Router} from '@angular/router';
import {Store} from '@ngrx/store';
import {MatDialog} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {AppMenuStateService} from 'src/app/common/store';
import {BackendConfigurationPnAdhocFoldersService, BackendConfigurationPnAdhocService} from '../../../../services';
import {AdhocStateService} from '../store';
import {AdhocLiveHint, AdhocLiveService} from '../../services/adhoc-live.service';
import {AdhocContainerComponent} from './adhoc-container.component';
import {adhocLivePropertyIds} from './live-property-ids';

const indexResult = (ids: number[], openCount = ids.length) =>
  ({success: true, model: {entities: ids.map((id) => ({id})), openCount, completedCount: 0, archivedCount: 0}});

/** The live wiring of the adhoc page: what it follows and when it reloads itself (phase 3, Task 5). */
describe('AdhocContainerComponent — live sync', () => {
  let component: AdhocContainerComponent;
  let state: any;
  let folders: any;
  let dialog: any;
  let filters$: BehaviorSubject<any>;
  let fakeLive: {hints$: Subject<AdhocLiveHint>; liveChanged$: Subject<boolean>; isLive: boolean; follow: ReturnType<typeof vi.fn>};

  function build(me: any = {role: 'employee', liveSync: true, propertyIds: [3, 4]}, filters: any = {}): void {
    const currentFilters = {tab: 'open', propertyId: null, folderId: null, noFolder: false, ...filters};
    filters$ = new BehaviorSubject<any>(currentFilters);
    state = {
      getTasks: vi.fn().mockReturnValue(of(indexResult([1, 2]))),
      getTasksQuiet: vi.fn().mockReturnValue(of(indexResult([5], 9))),
      getKpis: vi.fn().mockReturnValue(of({success: true, model: {open: 1}})),
      getKpisQuiet: vi.fn().mockReturnValue(of({success: true, model: {open: 1}})),
      loadProperties: vi.fn().mockReturnValue(of([])),
      loadTags: vi.fn().mockReturnValue(of([])),
      resetReferenceData: vi.fn(),
      markAccessDenied: vi.fn().mockReturnValue(false),
      getMe: vi.fn().mockReturnValue(of(me)),
      selectFolder: vi.fn(),
      currentFilters,
      currentPagination: {},
    };
    folders = {
      getFolders: vi.fn().mockReturnValue(of({success: true, model: []})),
      getFolderSummary: vi.fn().mockReturnValue(of({success: true, model: {allOpenCount: 0, noFolderOpenCount: 0}})),
      getFoldersQuiet: vi.fn().mockReturnValue(of({success: true, model: [{id: 1, name: 'Drift', parentId: null, depth: 1}]})),
      getFolderSummaryQuiet: vi.fn().mockReturnValue(of({success: true, model: {allOpenCount: 6, noFolderOpenCount: 2}})),
      moveTasks: vi.fn().mockReturnValue(of({success: true})),
    };
    dialog = {open: vi.fn(), afterAllClosed: new Subject<void>(), openDialogs: []};
    fakeLive = {hints$: new Subject<AdhocLiveHint>(), liveChanged$: new Subject<boolean>(), isLive: false, follow: vi.fn()};

    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot()],
      providers: [
        {provide: Router, useValue: {url: '/adhoc', navigate: vi.fn()}},
        {provide: ActivatedRoute, useValue: {snapshot: {firstChild: null}}},
        {provide: AppMenuStateService, useValue: {leftAppMenus$: of([]), getTitleByUrl: vi.fn().mockReturnValue('Adhoc')}},
        {provide: Store, useValue: {select: vi.fn().mockReturnValue(filters$), dispatch: vi.fn()}},
        {provide: MatDialog, useValue: dialog},
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
        {provide: AdhocStateService, useValue: state},
        {provide: BackendConfigurationPnAdhocService, useValue: {getTask: vi.fn()}},
        {provide: BackendConfigurationPnAdhocFoldersService, useValue: folders},
        // Component-level providers do not apply to runInInjectionContext.
        {provide: AdhocLiveService, useValue: fakeLive},
      ],
    });
    component = TestBed.runInInjectionContext(() => new AdhocContainerComponent());
    component.ngOnInit();
  }

  const hint = (taskIds: number[], kind: AdhocLiveHint['kind'] = 'changed') =>
    fakeLive.hints$.next({propertyId: 3, taskIds, kind});

  const setHidden = (hidden: boolean) => {
    Object.defineProperty(document, 'hidden', {configurable: true, get: () => hidden});
    document.dispatchEvent(new Event('visibilitychange'));
  };

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    component?.ngOnDestroy();
    vi.useRealTimers();
    Reflect.deleteProperty(document, 'hidden');
  });

  it('adhocLivePropertyIds: the filtered property, else every property of me', () => {
    expect(adhocLivePropertyIds(4, [3, 4])).toEqual([4]);
    expect(adhocLivePropertyIds(null, [3, 4])).toEqual([3, 4]);
    expect(adhocLivePropertyIds(null, [])).toEqual([]);
  });

  it('follows_me_propertyIds_when_liveSync_is_on_and_filter_is_all', () => {
    build({role: 'employee', liveSync: true, propertyIds: [3, 4]});
    expect(fakeLive.follow).toHaveBeenLastCalledWith([3, 4]);
  });

  it('follows_only_the_filtered_property', () => {
    build({role: 'employee', liveSync: true, propertyIds: [3, 4]}, {propertyId: 4});
    expect(fakeLive.follow).toHaveBeenLastCalledWith([4]);
  });

  it('follows the new property when the filter changes', () => {
    build({role: 'employee', liveSync: true, propertyIds: [3, 4]});
    state.currentFilters = {...state.currentFilters, propertyId: 3};
    filters$.next(state.currentFilters);
    expect(fakeLive.follow).toHaveBeenLastCalledWith([3]);
  });

  it('follows_nothing_and_polls_every_30s_when_liveSync_is_off', () => {
    build({role: 'employee', liveSync: false, propertyIds: [3, 4]});
    expect(fakeLive.follow).toHaveBeenLastCalledWith([]);
    expect(fakeLive.follow).not.toHaveBeenCalledWith([3, 4]);

    vi.advanceTimersByTime(30_499);
    expect(state.getTasksQuiet).not.toHaveBeenCalled();
    vi.advanceTimersByTime(1);
    expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(30_500);
    expect(state.getTasksQuiet).toHaveBeenCalledTimes(2);
  });

  it('follows nothing when me has no liveSync field', () => {
    build({role: 'employee', propertyIds: [3]});
    expect(fakeLive.follow).toHaveBeenLastCalledWith([]);
  });

  it('hint_reloads_the_list_quietly_once_after_500ms', () => {
    build();
    const userLoads = state.getTasks.mock.calls.length;
    hint([1]);
    hint([2]);
    vi.advanceTimersByTime(499);
    expect(state.getTasksQuiet).not.toHaveBeenCalled();
    vi.advanceTimersByTime(1);

    expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
    expect(state.getTasks).toHaveBeenCalledTimes(userLoads);
    expect(component.tasks).toEqual([{id: 5}]);
    expect(component.counts.open).toBe(9);
    expect(component.folders.map((f) => f.id)).toEqual([1]);
    expect(component.summary).toEqual({allOpenCount: 6, noFolderOpenCount: 2});
    expect(folders.getFolders).toHaveBeenCalledTimes(1); // only the first, user, load
  });

  it('joined and resync hints reload the list', () => {
    build();
    hint([], 'joined');
    vi.advanceTimersByTime(500);
    expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
    hint([], 'resync');
    vi.advanceTimersByTime(500);
    expect(state.getTasksQuiet).toHaveBeenCalledTimes(2);
  });

  it('hint_for_the_open_task_refreshes_the_panel', () => {
    build();
    const panel = {refreshFromLive: vi.fn()};
    component.panel = {mode: 'edit', taskId: 7};
    component.panelRef = panel as any;

    hint([7], 'removed');
    vi.advanceTimersByTime(500);
    expect(panel.refreshFromLive).toHaveBeenCalledTimes(1);
    expect(panel.refreshFromLive).toHaveBeenCalledWith(true);

    hint([8]);
    vi.advanceTimersByTime(500);
    expect(panel.refreshFromLive).toHaveBeenCalledTimes(1);

    hint([7]);
    vi.advanceTimersByTime(500);
    expect(panel.refreshFromLive).toHaveBeenLastCalledWith(false);
  });

  it('does not refresh a panel in create mode', () => {
    build();
    const panel = {refreshFromLive: vi.fn()};
    component.panel = {mode: 'create', taskId: null};
    component.panelRef = panel as any;
    hint([7]);
    vi.advanceTimersByTime(500);
    expect(panel.refreshFromLive).not.toHaveBeenCalled();
  });

  it('selection_is_pruned_to_listed_rows', () => {
    build();
    state.getTasksQuiet.mockReturnValue(of(indexResult([1])));
    component.selectedTaskIds = new Set([1, 2]);
    hint([2]);
    vi.advanceTimersByTime(500);
    expect([...component.selectedTaskIds]).toEqual([1]);
  });

  it('failed_quiet_reload_keeps_the_screen', () => {
    build();
    const before = component.tasks;
    const summaryBefore = component.summary;
    state.getTasksQuiet.mockReturnValue(throwError(() => new HttpErrorResponse({status: 403})));
    folders.getFoldersQuiet.mockReturnValue(throwError(() => new HttpErrorResponse({status: 500})));
    hint([1]);
    vi.advanceTimersByTime(500);

    expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
    expect(component.tasks).toBe(before);
    expect(component.summary).toBe(summaryBefore);
    expect(component.accessDenied).toBe(false);
    expect(state.markAccessDenied).not.toHaveBeenCalled();
  });

  it('an unsuccessful quiet answer keeps the rows', () => {
    build();
    const before = component.tasks;
    state.getTasksQuiet.mockReturnValue(of({success: false}));
    hint([1]);
    vi.advanceTimersByTime(500);
    expect(component.tasks).toBe(before);
  });

  it('a_user_load_beats_a_late_quiet_answer', () => {
    build();
    const quiet$ = new Subject<any>();
    state.getTasksQuiet.mockReturnValue(quiet$);
    hint([1]);
    vi.advanceTimersByTime(500);
    expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);

    state.getTasks.mockReturnValue(of(indexResult([20])));
    filters$.next({...state.currentFilters, tab: 'done'});
    expect(component.tasks).toEqual([{id: 20}]);

    quiet$.next(indexResult([10]));
    expect(component.tasks).toEqual([{id: 20}]);
  });

  it('a hint during a running quiet reload is not lost', () => {
    build();
    const quiet$ = new Subject<any>();
    state.getTasksQuiet.mockReturnValue(quiet$);
    hint([1]);
    vi.advanceTimersByTime(500);
    hint([2]);
    vi.advanceTimersByTime(500);
    expect(state.getTasksQuiet).toHaveBeenCalledTimes(1); // held: the first reload still runs

    state.getTasksQuiet.mockReturnValue(of(indexResult([5])));
    quiet$.next(indexResult([4]));
    quiet$.complete();
    vi.advanceTimersByTime(500);
    expect(state.getTasksQuiet).toHaveBeenCalledTimes(2);
    expect(component.tasks).toEqual([{id: 5}]);
  });

  it('tab_shown_again_reloads_once', () => {
    build();
    setHidden(true);
    vi.advanceTimersByTime(1_000);
    setHidden(false);
    vi.advanceTimersByTime(500);
    expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(29_000);
    expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
  });

  it('no_reload_while_hidden', () => {
    build();
    setHidden(true);
    hint([1]);
    vi.advanceTimersByTime(600_000);
    expect(state.getTasksQuiet).not.toHaveBeenCalled();
    expect(vi.getTimerCount()).toBe(0);
  });

  it('a live change re-arms the poll at the live interval', () => {
    build();
    fakeLive.isLive = true;
    fakeLive.liveChanged$.next(true);
    vi.advanceTimersByTime(60_000);
    expect(state.getTasksQuiet).not.toHaveBeenCalled();
    vi.advanceTimersByTime(240_500);
    expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
  });

  it('background_kpis_keep_ready_state', () => {
    build({role: 'leader', liveSync: true, propertyIds: [3]});
    expect(component.kpiState).toBe('ready');
    const shown = component.kpis;
    const kpis$ = new Subject<any>();
    state.getKpisQuiet.mockReturnValue(kpis$);
    const userLoads = state.getKpis.mock.calls.length;

    hint([1]);
    vi.advanceTimersByTime(500);
    // The background load is the quiet read (BACKGROUND_CHECK: it never signs anyone out).
    expect(state.getKpisQuiet).toHaveBeenCalledTimes(1);
    expect(state.getKpis).toHaveBeenCalledTimes(userLoads);
    expect(component.kpiState).toBe('ready');
    expect(component.kpis).toBe(shown);

    kpis$.next({success: true, model: {open: 2}});
    expect(component.kpiState).toBe('ready');
    expect(component.kpis).toEqual({open: 2});
  });

  it('a failed background KPI load changes nothing', () => {
    build({role: 'leader', liveSync: true, propertyIds: [3]});
    const shown = component.kpis;
    state.getKpisQuiet.mockReturnValue(throwError(() => new HttpErrorResponse({status: 403})));
    hint([1]);
    vi.advanceTimersByTime(500);
    expect(component.kpiState).toBe('ready');
    expect(component.kpis).toBe(shown);

    state.getKpisQuiet.mockReturnValue(of({success: false}));
    hint([1]);
    vi.advanceTimersByTime(500);
    expect(component.kpiState).toBe('ready');
    expect(component.kpis).toBe(shown);
  });

  it('no_quiet_reload_while_access_denied', () => {
    build();
    state.accessDenied = true;
    hint([1]);
    vi.advanceTimersByTime(60_000);
    component.reloadQuietly();
    expect(state.getTasksQuiet).not.toHaveBeenCalled();
    expect(folders.getFoldersQuiet).not.toHaveBeenCalled();
  });

  describe('a reload held while busy runs once the page settles, and the poll resumes', () => {
    it('after a row drag ends', () => {
      build({role: 'employee', liveSync: false, propertyIds: []});
      component.onRowDragStart([1]);
      vi.advanceTimersByTime(30_500); // the poll fires while busy: held
      expect(state.getTasksQuiet).not.toHaveBeenCalled();

      component.onRowDragEnd();
      vi.advanceTimersByTime(500);
      expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);

      vi.advanceTimersByTime(30_500); // re-armed
      expect(state.getTasksQuiet).toHaveBeenCalledTimes(2);
    });

    it('after rows are dropped on a folder', () => {
      build();
      component.onRowDragStart([1]);
      hint([1]);
      vi.advanceTimersByTime(500);
      expect(state.getTasksQuiet).not.toHaveBeenCalled();
      state.getTasks.mockClear();

      component.onTasksDropped({folderId: 1});
      // The move reloads the list as a user load, which supersedes the held hint's list reload.
      expect(state.getTasks).toHaveBeenCalledTimes(1);
      vi.advanceTimersByTime(31_000);
      expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
    });

    it('after the last dialog closes', () => {
      build();
      dialog.openDialogs = [{}];
      hint([1]);
      vi.advanceTimersByTime(500);
      expect(state.getTasksQuiet).not.toHaveBeenCalled();

      dialog.openDialogs = [];
      dialog.afterAllClosed.next();
      vi.advanceTimersByTime(500);
      expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
      vi.advanceTimersByTime(30_500);
      expect(state.getTasksQuiet).toHaveBeenCalledTimes(2);
    });

    it('after a user load finishes or fails', () => {
      build();
      const user$ = new Subject<any>();
      state.getTasks.mockReturnValue(user$);
      component.updateTable();
      vi.advanceTimersByTime(30_500); // the poll fires while the user load runs: held
      expect(state.getTasksQuiet).not.toHaveBeenCalled();

      user$.error(new Error('network'));
      vi.advanceTimersByTime(500);
      expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
      vi.advanceTimersByTime(30_500);
      expect(state.getTasksQuiet).toHaveBeenCalledTimes(2);
    });
  });

  describe('Regler', () => {
    const route = () => TestBed.inject(ActivatedRoute) as any;

    it('no background reload while Regler is shown; leaving it reloads once', () => {
      build({role: 'leader', liveSync: false, propertyIds: [3]});
      route().snapshot.firstChild = {routeConfig: {path: 'rules'}};
      const kpiLoads = state.getKpisQuiet.mock.calls.length;
      hint([1]);
      vi.advanceTimersByTime(30_500); // a hint and a poll fire while Regler is shown
      expect(state.getTasksQuiet).not.toHaveBeenCalled();
      expect(folders.getFoldersQuiet).not.toHaveBeenCalled();
      expect(state.getKpisQuiet).toHaveBeenCalledTimes(kpiLoads);

      route().snapshot.firstChild = null;
      component.onOutletDeactivate();
      vi.advanceTimersByTime(500);
      expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
      expect(folders.getFoldersQuiet).toHaveBeenCalledTimes(1);
    });
  });

  describe('KPIs at most every 5 min without a hint', () => {
    it('the 30-s poll reloads list and folders, and the KPIs only once 5 min have passed', () => {
      build({role: 'leader', liveSync: false, propertyIds: [3]});
      vi.advanceTimersByTime(30_500);
      expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
      expect(folders.getFoldersQuiet).toHaveBeenCalledTimes(1);
      expect(state.getKpisQuiet).not.toHaveBeenCalled();

      vi.advanceTimersByTime(30_500 * 8); // 274.5 s: the 9th poll, still under 5 min
      expect(state.getTasksQuiet).toHaveBeenCalledTimes(9);
      expect(state.getKpisQuiet).not.toHaveBeenCalled();

      vi.advanceTimersByTime(30_500); // 305 s
      expect(state.getTasksQuiet).toHaveBeenCalledTimes(10);
      expect(state.getKpisQuiet).toHaveBeenCalledTimes(1);

      vi.advanceTimersByTime(30_500); // the 5 min start over
      expect(state.getKpisQuiet).toHaveBeenCalledTimes(1);
    });

    it('a focus reload reloads list and folders but not the KPIs', () => {
      build({role: 'leader', liveSync: true, propertyIds: [3]});
      setHidden(true);
      setHidden(false);
      vi.advanceTimersByTime(500);
      expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
      expect(folders.getFoldersQuiet).toHaveBeenCalledTimes(1);
      expect(state.getKpisQuiet).not.toHaveBeenCalled();
    });

    it('a joined or resync hint does not reload the KPIs; a changed or removed hint does', () => {
      build({role: 'leader', liveSync: true, propertyIds: [3]});
      hint([], 'resync');
      vi.advanceTimersByTime(500);
      expect(state.getTasksQuiet).toHaveBeenCalledTimes(1);
      expect(state.getKpisQuiet).not.toHaveBeenCalled();

      hint([1], 'removed');
      vi.advanceTimersByTime(500);
      expect(state.getKpisQuiet).toHaveBeenCalledTimes(1);
    });

    it('a foreground load is unchanged and restarts the 5 min', () => {
      build({role: 'leader', liveSync: false, propertyIds: [3]});
      vi.advanceTimersByTime(200_000);
      const userKpis = state.getKpis.mock.calls.length;
      component.updateTable();
      expect(state.getKpis).toHaveBeenCalledTimes(userKpis + 1);
      vi.advanceTimersByTime(299_000);
      expect(state.getTasksQuiet.mock.calls.length).toBeGreaterThan(0);
      expect(state.getKpisQuiet).not.toHaveBeenCalled();
    });
  });

  it('the newest folder answer wins over an older one still on its way', () => {
    build();
    const older$ = new Subject<any>();
    folders.getFoldersQuiet.mockReturnValueOnce(older$);
    hint([1]);
    vi.advanceTimersByTime(500);
    folders.getFoldersQuiet.mockReturnValue(of({success: true, model: [{id: 2, name: 'Stalde', parentId: null, depth: 1}]}));
    component.reloadQuietly();
    expect(component.folders.map((f) => f.id)).toEqual([2]);

    older$.next({success: true, model: [{id: 1, name: 'Drift', parentId: null, depth: 1}]});
    older$.complete();
    expect(component.folders.map((f) => f.id)).toEqual([2]);
  });

  it('destroy_disposes_the_refresh', () => {
    build();
    hint([1]);
    expect(vi.getTimerCount()).toBeGreaterThan(0);
    component.ngOnDestroy();
    expect(vi.getTimerCount()).toBe(0);
    hint([2]);
    document.dispatchEvent(new Event('visibilitychange'));
    vi.advanceTimersByTime(600_000);
    expect(state.getTasksQuiet).not.toHaveBeenCalled();
    component = undefined as any; // destroyed once, as Angular does
  });
});
