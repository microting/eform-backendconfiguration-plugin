import {CommonModule} from '@angular/common';
import {describe, it, expect, beforeEach, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
// The real component graph reaches host eform-cases -> ng-gallery, which throws
// "Cannot access 'GalleryItemComponent' before initialization" under the Angular
// test builder; the gallery is not under test, so stub the package.
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));
import {EMPTY, of, Subject, throwError} from 'rxjs';
import {HttpErrorResponse} from '@angular/common/http';
import {NO_ERRORS_SCHEMA} from '@angular/core';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Router, ActivatedRoute} from '@angular/router';
import {Store} from '@ngrx/store';
import {MatDialog} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {AppMenuStateService} from 'src/app/common/store';
import {BackendConfigurationPnAdhocFoldersService, BackendConfigurationPnAdhocService} from '../../../../services';
import {BehaviorSubject} from 'rxjs';
import {By} from '@angular/platform-browser';

/** AdhocStateService.markAccessDenied as the stubs need it: the 403 sets the stub's flag. */
function denyOn403(this: {accessDenied?: boolean}, err: unknown): boolean {
  const denied = err instanceof HttpErrorResponse && err.status === 403;
  if (denied) {
    this.accessDenied = true;
  }
  return denied;
}

/** The folders service as the container sees it: an empty tree unless a test says otherwise. */
function foldersServiceStub(): any {
  return {
    getFolders: vi.fn().mockReturnValue(of({success: true, model: []})),
    getFolderSummary: vi.fn().mockReturnValue(of({success: true, model: {allOpenCount: 0, noFolderOpenCount: 0}})),
    createFolder: vi.fn().mockReturnValue(of({success: true, model: {}})),
    renameFolder: vi.fn().mockReturnValue(of({success: true, model: {}})),
    moveFolder: vi.fn().mockReturnValue(of({success: true})),
    deleteFolder: vi.fn().mockReturnValue(of({success: true, model: {dryRun: false, folderCount: 1, movedTaskCount: 0}})),
    moveTasks: vi.fn().mockReturnValue(of({success: true, model: {moved: 1}})),
  };
}
import {AdhocStateService} from '../store';
import {AdhocContainerComponent} from './adhoc-container.component';
import {detectChanges} from '../../../../testing/detect-changes';
import {AdhocRulesComponent} from '../adhoc-rules/adhoc-rules.component';
import {AdhocLiveService} from '../../services/adhoc-live.service';

/** The page's live hub as the specs see it: never live, no hints (adhoc-container.live.spec.ts covers the wiring). */
const fakeLive = () => ({hints$: new Subject<never>(), liveChanged$: new Subject<boolean>(), isLive: false, follow: vi.fn()});

/**
 * Spy-provider unit test for `AdhocContainerComponent`, run through the
 * host's `ng test`.
 *
 * Uses TestBed.runInInjectionContext rather than `new Component(...)`,
 * because this component uses inject() field injection and has no
 * constructor.
 */
describe('AdhocContainerComponent', () => {
  let adhocServiceSpy: any;
  let dialogSpy: any;
  let adhocStateServiceSpy: any;
  let component: AdhocContainerComponent;

  function buildComponent(): AdhocContainerComponent {
    adhocServiceSpy = {getTask: vi.fn()};
    dialogSpy = {open: vi.fn().mockReturnValue({afterClosed: () => of(false)}), afterAllClosed: EMPTY, openDialogs: []};
    adhocStateServiceSpy = {
      getTasks: vi.fn().mockReturnValue(of({success: true, model: {entities: [], openCount: 0, completedCount: 0, archivedCount: 0}})),
      loadProperties: vi.fn().mockReturnValue(of([])),
      loadTags: vi.fn().mockReturnValue(of([])),
      resetReferenceData: vi.fn(),
      markAccessDenied: denyOn403,
      getMe: vi.fn().mockReturnValue(of(null)),
      selectFolder: vi.fn(),
      currentFilters: {tab: 'open'},
      currentPagination: {},
    };

    TestBed.configureTestingModule({
      providers: [
        {provide: Router, useValue: {url: '/adhoc'}},
        {provide: ActivatedRoute, useValue: {snapshot: {firstChild: null}}},
        {provide: AppMenuStateService, useValue: {leftAppMenus$: of([]), getTitleByUrl: vi.fn().mockReturnValue('Adhoc')}},
        {provide: Store, useValue: {select: vi.fn().mockReturnValue(of({})), dispatch: vi.fn()}},
        {provide: MatDialog, useValue: dialogSpy},
        {provide: AdhocLiveService, useValue: fakeLive()},
        // dialogConfigHelper reads overlay.scrollStrategies.reposition().
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
        {provide: AdhocStateService, useValue: adhocStateServiceSpy},
        {provide: BackendConfigurationPnAdhocService, useValue: adhocServiceSpy},
        {provide: BackendConfigurationPnAdhocFoldersService, useValue: foldersServiceStub()},
      ],
      imports: [TranslateModule.forRoot()],
    });

    return TestBed.runInInjectionContext(() => new AdhocContainerComponent());
  }

  beforeEach(() => {
    component = buildComponent();
  });

  describe('side panel (WS-O)', () => {
    /** A panel stand-in: `blocks` = it has unsaved work and holds the leave until "Kassér". */
    const panelStub = (blocks: boolean) => {
      const stub: any = {pendingLeave: null as null | (() => void), pendingStay: null as null | (() => void), hasUnsavedWork: blocks};
      stub.requestLeave = vi.fn((proceed: () => void, stay?: () => void) => {
        if (blocks) {
          stub.pendingLeave = proceed;
          stub.pendingStay = stay ?? null;
          return false;
        }
        proceed();
        return true;
      });
      return stub;
    };

    it('canLeave_withoutUnsavedWork_isTrue', () => {
      expect(component.canLeave()).toBe(true);
      component.panelRef = panelStub(false);
      expect(component.canLeave()).toBe(true);
    });

    it('canLeave_withUnsavedWork_waitsForTheAnswer', async () => {
      const stub = panelStub(true);
      component.panelRef = stub;
      const kept = component.canLeave() as Promise<boolean>;
      stub.pendingStay();
      await expect(kept).resolves.toBe(false);

      const left = component.canLeave() as Promise<boolean>;
      stub.pendingLeave();
      await expect(left).resolves.toBe(true);
    });

    it('rowClick_opensPanelForThatTask', () => {
      component.onViewTask({id: 42, title: 'Skift pære'} as any);
      expect(component.panel).toEqual({mode: 'edit', taskId: 42});
      expect(adhocServiceSpy.getTask).not.toHaveBeenCalled();
      expect(dialogSpy.open).not.toHaveBeenCalled();
    });

    it('newTask_opensCreatePanel', () => {
      component.openCreateTask();
      expect(component.panel).toEqual({mode: 'create', taskId: null});
    });

    it('newTask_withSelectedFolderAsDefault', () => {
      adhocStateServiceSpy.currentFilters = {tab: 'open', folderId: 11, noFolder: false};
      expect(component.folderSelection.folderId).toBe(11);
    });

    it('rowClick_whilePanelBlocks_keepsPanelAndRow', () => {
      component.openPanel(42);
      const stub = panelStub(true);
      component.panelRef = stub;
      component.openPanel(43);
      expect(component.panel).toEqual({mode: 'edit', taskId: 42});
      stub.pendingLeave();
      expect(component.panel).toEqual({mode: 'edit', taskId: 43});
    });

    it('rowClick_sameTask_isNoOp', () => {
      component.openPanel(42);
      const stub = panelStub(false);
      component.panelRef = stub;
      component.openPanel(42);
      expect(stub.requestLeave).not.toHaveBeenCalled();
    });

    it('openTask_fromCopy_switchesPanel', () => {
      component.openPanel(42);
      component.panelRef = panelStub(false);
      component.openPanel(70);
      expect(component.panel).toEqual({mode: 'edit', taskId: 70});
    });

    it('panelChanged_reloadsListAndTree', () => {
      const updateTable = vi.spyOn(component, 'updateTable').mockImplementation(() => undefined);
      const loadFolders = vi.spyOn(component, 'loadFolders').mockImplementation(() => undefined);
      component.onPanelChanged();
      expect(updateTable).toHaveBeenCalledTimes(1);
      expect(loadFolders).toHaveBeenCalledTimes(1);
    });

    it('panelClosed_returnsFocusToRow', async () => {
      const row = document.createElement('tr');
      row.setAttribute('data-task-id', '42');
      row.tabIndex = 0;
      document.body.appendChild(row);
      try {
        component.openPanel(42);
        component.onPanelClosed();
        expect(component.panel).toBeNull();
        await Promise.resolve();
        expect(document.activeElement).toBe(row);
      } finally {
        row.remove();
      }
    });
  });

  // #1379 refresh button.
  describe('refresh', () => {
    const indexResult = (openCount: number) =>
      ({success: true, model: {entities: [{id: 7}], openCount, completedCount: 2, archivedCount: 3}});

    const landOnRules = (): void => {
      // The stub's snapshot is a plain object, so the route can be moved in place.
      (TestBed.inject(ActivatedRoute) as any).snapshot.firstChild = {routeConfig: {path: 'rules'}};
    };

    const rulesStub = (reload: () => any): AdhocRulesComponent => {
      const rules = Object.create(AdhocRulesComponent.prototype) as AdhocRulesComponent;
      rules.reload = vi.fn(reload);
      return rules;
    };

    it('on Overblik re-fetches the list and updates rows and status counts', () => {
      adhocStateServiceSpy.getTasks.mockReturnValue(of(indexResult(5)));

      component.refresh();

      expect(adhocStateServiceSpy.getTasks).toHaveBeenCalledTimes(1);
      expect(component.tasks).toEqual([{id: 7}]);
      expect(component.counts).toEqual({toDistribute: 0, open: 5, done: 2, archived: 3});
      expect(component.refreshing).toBe(false);
    });

    it('is disabled while the request is in flight and ignores a second click', () => {
      const response$ = new Subject<any>();
      adhocStateServiceSpy.getTasks.mockReturnValue(response$);

      component.refresh();
      expect(component.refreshing).toBe(true);
      component.refresh();
      expect(adhocStateServiceSpy.getTasks).toHaveBeenCalledTimes(1);

      response$.next(indexResult(1));
      response$.complete();
      expect(component.refreshing).toBe(false);
    });

    it('re-enables when the request fails', () => {
      const response$ = new Subject<any>();
      adhocStateServiceSpy.getTasks.mockReturnValue(response$);

      component.refresh();
      response$.error(new Error('network'));

      expect(component.refreshing).toBe(false);
    });

    it('refresh_onRulesView_reloadsRules (not the list)', () => {
      landOnRules();
      const rules$ = new Subject<any>();
      const rules = rulesStub(() => rules$.subscribe());
      component.onOutletActivate(rules);

      component.refresh();

      expect(rules.reload).toHaveBeenCalledTimes(1);
      expect(adhocStateServiceSpy.getTasks).not.toHaveBeenCalled();
      expect(component.refreshing).toBe(true);
      rules$.complete();
      expect(component.refreshing).toBe(false);
    });

    it('does nothing on Regler once the rules component is deactivated', () => {
      landOnRules();
      const rules = rulesStub(() => of(null).subscribe());
      component.onOutletActivate(rules);
      component.onOutletDeactivate();

      component.refresh();

      expect(rules.reload).not.toHaveBeenCalled();
      expect(component.refreshing).toBe(false);
    });
  });
});

/**
 * Regler (spec §18 Web 6, P1/P2): the right-aligned tab after the list tabs, a child route `rules` rendered in the
 * container's outlet. Rendered through TestBed; the filters, table, pagination and router-outlet are unknown
 * elements under NO_ERRORS_SCHEMA.
 */
describe('AdhocContainerComponent — Regler tab and route', () => {
  let fixture: ComponentFixture<AdhocContainerComponent>;
  let routerSpy: {url: string; navigate: Mock};
  let routeStub: {snapshot: {firstChild: any}};
  let stateStub: any;

  const tab = (name: string): HTMLButtonElement => fixture.nativeElement.querySelector(`#adhocTab-${name}`);
  const q = (sel: string): HTMLElement | null => fixture.nativeElement.querySelector(sel);

  /** Simulates the router landing on a URL: the snapshot is replaced, as on any navigation. */
  const landOn = (path: 'rules' | null): void => {
    routeStub.snapshot = {firstChild: path ? {routeConfig: {path}} : null};
    detectChanges(fixture);
  };

  function render(me: any = {role: 'owner'}, path: 'rules' | null = null, tab: string = 'open'): void {
    routerSpy = {url: '/adhoc-tasks', navigate: vi.fn().mockResolvedValue(true)};
    routeStub = {snapshot: {firstChild: path ? {routeConfig: {path}} : null}};
    stateStub = {
      getTasks: vi.fn().mockReturnValue(of({success: true, model: {entities: [], openCount: 0, completedCount: 0, archivedCount: 0}})),
      loadProperties: vi.fn().mockReturnValue(of([])),
      loadTags: vi.fn().mockReturnValue(of([])),
      resetReferenceData: vi.fn(),
      markAccessDenied: denyOn403,
      getMe: vi.fn().mockReturnValue(me instanceof Error ? throwError(() => me) : of(me)),
      selectFolder: vi.fn(),
      selectTab: vi.fn().mockImplementation((t: string) => (stateStub.currentFilters = {...stateStub.currentFilters, tab: t})),
      selectPeriod: vi.fn(),
      getKpis: vi.fn().mockReturnValue(of({success: true, model: null})),
      today: '2026-12-08',
      currentFilters: {tab, period: '90', periodFrom: null, periodTo: null},
      currentPagination: {},
    };

    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot()],
      providers: [
        {provide: Router, useValue: routerSpy},
        {provide: ActivatedRoute, useValue: routeStub},
        {provide: AppMenuStateService, useValue: {leftAppMenus$: of([]), getTitleByUrl: vi.fn().mockReturnValue('Adhoc')}},
        {provide: Store, useValue: {select: vi.fn().mockReturnValue(of({})), dispatch: vi.fn()}},
        {provide: MatDialog, useValue: {open: vi.fn(), afterAllClosed: EMPTY, openDialogs: []}},
        {provide: AdhocLiveService, useValue: fakeLive()},
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
        {provide: AdhocStateService, useValue: stateStub},
        {provide: BackendConfigurationPnAdhocService, useValue: {getTask: vi.fn()}},
        {provide: BackendConfigurationPnAdhocFoldersService, useValue: foldersServiceStub()},
      ],
      schemas: [NO_ERRORS_SCHEMA],
    }).overrideComponent(AdhocContainerComponent, {set: {imports: [CommonModule, TranslateModule], schemas: [NO_ERRORS_SCHEMA]}});

    // The component provides its own AdhocLiveService; the fake replaces it there too.
    TestBed.overrideProvider(AdhocLiveService, {useValue: fakeLive()});
    fixture = TestBed.createComponent(AdhocContainerComponent);
    detectChanges(fixture);
  }

  afterEach(() => {
    fixture.destroy();
  });

  it('noViewSwitcher', () => {
    render();
    expect(q('.adhoc-view-toggle')).toBeNull();
    expect(q('#backend-configuration-pn-adhoc-view-history')).toBeNull();
    expect(q('#backend-configuration-pn-adhoc-view-list')).toBeNull();
  });

  it('rulesTab_shownForOwnerAdhocLeader_hiddenForEmployeeNoneAndFailedMe', () => {
    for (const role of ['owner', 'adhoc', 'leader']) {
      render({role});
      expect(tab('rules')).not.toBeNull();
      expect(tab('rules').getAttribute('role')).toBe('tab');
      expect(tab('rules').classList).toContain('adhoc-tab--end');
      expect(tab('rules').textContent).toContain('rule');
      expect(tab('rules').textContent).toContain('Rules');
      // Regler comes after the four list tabs.
      const ids = Array.from(fixture.nativeElement.querySelectorAll('#adhocTabs button[role="tab"]')).map((b: any) => b.id);
      expect(ids).toEqual(['adhocTab-toDistribute', 'adhocTab-open', 'adhocTab-done', 'adhocTab-archived', 'adhocTab-rules']);
      fixture.destroy();
      TestBed.resetTestingModule();
    }
    for (const me of [{role: 'employee'}, {role: 'none'}, null, new HttpErrorResponse({status: 500})]) {
      render(me);
      expect(tab('rules')).toBeNull();
      fixture.destroy();
      TestBed.resetTestingModule();
    }
    render();
  });

  it('rulesTab_navigatesToRules_andIsTheOnlyActiveTab', () => {
    render();
    tab('rules').click();
    expect(routerSpy.navigate).toHaveBeenCalledWith(['rules'], {relativeTo: routeStub});

    landOn('rules');
    expect(tab('rules').classList).toContain('tab--active');
    expect(tab('rules').getAttribute('aria-selected')).toBe('true');
    expect(tab('rules').getAttribute('tabindex')).toBe('0');
    for (const t of ['toDistribute', 'open', 'done', 'archived']) {
      expect(tab(t).classList).not.toContain('tab--active');
      expect(tab(t).getAttribute('aria-selected')).toBe('false');
      expect(tab(t).getAttribute('tabindex')).toBe('-1');
    }

    routerSpy.navigate.mockClear();
    tab('rules').click(); // already there
    expect(routerSpy.navigate).not.toHaveBeenCalled();
  });

  it('onRulesView_filtersTreeListAndPeriodHidden_tabsAndNewTaskShown', () => {
    render({role: 'owner'}, 'rules', 'done');
    expect(q('app-adhoc-filters')).toBeNull();
    expect(q('#main-list-view')).toBeNull();
    expect(q('app-adhoc-period-filter')).toBeNull();
    expect(q('#adhocTabs')).not.toBeNull();
    expect(q('#backend-configuration-pn-adhoc-new-task')).not.toBeNull();
    expect(q('router-outlet')).not.toBeNull();
  });

  it('listTab_fromRulesView_navigatesBackAndSelects', () => {
    render({role: 'owner'}, 'rules');
    tab('done').click();
    expect(routerSpy.navigate).toHaveBeenCalledWith(['./'], {relativeTo: routeStub});
    expect(stateStub.selectTab).toHaveBeenCalledWith('done');

    // The tab that was active before Regler is selected again too (it reloads the list).
    landOn('rules');
    stateStub.selectTab.mockClear();
    tab('done').click();
    expect(stateStub.selectTab).toHaveBeenCalledWith('done');
  });

  it('employeeOnRulesUrl_isSentToTheList, and the Regler outlet is never rendered for them', () => {
    render({role: 'employee'}, 'rules');
    expect(routerSpy.navigate).toHaveBeenCalledWith(['./'], {relativeTo: routeStub});
    expect(q('router-outlet')).toBeNull();
  });

  it('the Regler outlet waits for me', () => {
    render(null, 'rules');
    expect(q('router-outlet')).toBeNull();
  });

  it('a failed me (not 403) on the rules URL also lands on the list', () => {
    render(new HttpErrorResponse({status: 500}), 'rules');
    expect(routerSpy.navigate).toHaveBeenCalledWith(['./'], {relativeTo: routeStub});
    expect(stateStub.accessDenied).toBeUndefined();
  });

  it('a leader on the rules URL stays there', () => {
    render({role: 'leader'}, 'rules');
    expect(routerSpy.navigate).not.toHaveBeenCalled();
  });

  it('arrowKeys_reachTheRulesTab', () => {
    render();
    tab('archived').dispatchEvent(new KeyboardEvent('keydown', {key: 'ArrowRight', bubbles: true, cancelable: true}));
    expect(routerSpy.navigate).toHaveBeenLastCalledWith(['rules'], {relativeTo: routeStub});
    expect(document.activeElement).toBe(tab('rules'));

    landOn('rules');
    tab('rules').dispatchEvent(new KeyboardEvent('keydown', {key: 'ArrowRight', bubbles: true, cancelable: true}));
    expect(stateStub.selectTab).toHaveBeenLastCalledWith('toDistribute'); // wraps

    landOn(null);
    routerSpy.navigate.mockClear();
    tab('open').dispatchEvent(new KeyboardEvent('keydown', {key: 'End', bubbles: true, cancelable: true}));
    expect(routerSpy.navigate).toHaveBeenLastCalledWith(['rules'], {relativeTo: routeStub});
  });

  it('periodRow_onlyOnDoneAndArchived', () => {
    for (const t of ['done', 'archived']) {
      render({role: 'owner'}, null, t);
      const row = fixture.debugElement.query(By.css('app-adhoc-period-filter'));
      expect(row).not.toBeNull();
      expect(row.properties['value']).toEqual({tab: t, period: '90', periodFrom: null, periodTo: null});
      expect(row.properties['today']).toBe('2026-12-08');
      expect(row.properties['archived']).toBe(t === 'archived');
      fixture.destroy();
      TestBed.resetTestingModule();
    }
    for (const t of ['open', 'toDistribute']) {
      render({role: 'owner'}, null, t);
      expect(q('app-adhoc-period-filter')).toBeNull();
      fixture.destroy();
      TestBed.resetTestingModule();
    }
    render({role: 'owner'}, null, 'done');
    stateStub.accessDenied = true;
    detectChanges(fixture);
    expect(q('app-adhoc-period-filter')).toBeNull();
  });

  it('periodChange_callsSelectPeriod', () => {
    render({role: 'owner'}, null, 'done');
    const value = {period: '30', periodFrom: null, periodTo: null};
    fixture.debugElement.query(By.css('app-adhoc-period-filter')).triggerEventHandler('valueChange', value);
    expect(stateStub.selectPeriod).toHaveBeenCalledWith(value);
  });
});

describe('AdhocContainerComponent — no access (403)', () => {
  let fixture: ComponentFixture<AdhocContainerComponent>;
  let getTasks: Mock;
  let loadTags: Mock;
  let loadProperties: Mock;

  beforeEach(() => {
    loadTags = vi.fn().mockReturnValue(of([]));
    loadProperties = vi.fn().mockReturnValue(of([]));
  });

  function render(): void {
    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot()],
      providers: [
        {provide: Router, useValue: {url: '/adhoc-tasks', navigate: vi.fn()}},
        {provide: ActivatedRoute, useValue: {snapshot: {firstChild: null}}},
        {provide: AppMenuStateService, useValue: {leftAppMenus$: of([]), getTitleByUrl: vi.fn().mockReturnValue('Adhoc')}},
        {provide: Store, useValue: {select: vi.fn().mockReturnValue(of({})), dispatch: vi.fn()}},
        {provide: MatDialog, useValue: {open: vi.fn(), afterAllClosed: EMPTY, openDialogs: []}},
        {provide: AdhocLiveService, useValue: fakeLive()},
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
        {
          provide: AdhocStateService,
          useValue: {
            getTasks,
            loadProperties,
            loadTags,
            resetReferenceData: vi.fn(),
            markAccessDenied: denyOn403,
            getMe: vi.fn().mockReturnValue(of(null)),
            selectFolder: vi.fn(),
            currentFilters: {tab: 'open'},
            currentPagination: {},
          },
        },
        {provide: BackendConfigurationPnAdhocService, useValue: {getTask: vi.fn()}},
        {provide: BackendConfigurationPnAdhocFoldersService, useValue: foldersServiceStub()},
      ],
      schemas: [NO_ERRORS_SCHEMA],
    }).overrideComponent(AdhocContainerComponent, {set: {imports: [CommonModule, TranslateModule], schemas: [NO_ERRORS_SCHEMA]}});

    // The component provides its own AdhocLiveService; the fake replaces it there too.
    TestBed.overrideProvider(AdhocLiveService, {useValue: fakeLive()});
    fixture = TestBed.createComponent(AdhocContainerComponent);
    detectChanges(fixture);
  }

  afterEach(() => {
    fixture.destroy();
  });

  it('shows the no-access state on 403', () => {
    getTasks = vi.fn().mockReturnValue(throwError(() => new HttpErrorResponse({status: 403})));
    render();

    expect(fixture.nativeElement.querySelector('#adhoc-no-access')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('#main-list-view')).toBeNull();
    expect(fixture.nativeElement.querySelector('#backend-configuration-pn-adhoc-new-task')).toBeNull();
    // The page only swaps its body; it has no path to signing the user out (the interceptor keeps the
    // session on a genuine 403 after its token refresh).
    expect(fixture.componentInstance.accessDenied).toBe(true);
  });

  it('keeps the table on other errors', () => {
    getTasks = vi.fn().mockReturnValue(throwError(() => new HttpErrorResponse({status: 500})));
    render();

    expect(fixture.nativeElement.querySelector('#adhoc-no-access')).toBeNull();
    expect(fixture.nativeElement.querySelector('#main-list-view')).not.toBeNull();
  });

  it('shows the no-access state when a reference-data load gets the 403 first', () => {
    getTasks = vi.fn().mockReturnValue(of({success: true, model: {entities: [], openCount: 0, completedCount: 0, archivedCount: 0}}));
    loadTags = vi.fn().mockReturnValue(throwError(() => new HttpErrorResponse({status: 403})));
    render();

    expect(fixture.nativeElement.querySelector('#adhoc-no-access')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('#main-list-view')).toBeNull();
  });

  it('does not let a failed reference-data load reach the unhandled-error path', () => {
    getTasks = vi.fn().mockReturnValue(of({success: true, model: {entities: [], openCount: 0, completedCount: 0, archivedCount: 0}}));
    loadProperties = vi.fn().mockReturnValue(throwError(() => new HttpErrorResponse({status: 500})));

    expect(() => render()).not.toThrow();
    expect(fixture.nativeElement.querySelector('#adhoc-no-access')).toBeNull();
  });
});

/** The list's tabs (spec §18 Web 1): workspace .tabs with counts, the red "Til fordeling" badge, roving focus. */
describe('AdhocContainerComponent — tabs', () => {
  let fixture: ComponentFixture<AdhocContainerComponent>;
  let stateStub: any;
  let routeStub: {snapshot: {firstChild: any}};

  const tab = (name: string): HTMLButtonElement => fixture.nativeElement.querySelector(`#adhocTab-${name}`);

  function render(model: any = {entities: [], toDistributeCount: 0, openCount: 4, completedCount: 2, archivedCount: 1}): void {
    routeStub = {snapshot: {firstChild: null}};
    stateStub = {
      getTasks: vi.fn().mockReturnValue(of({success: true, model})),
      loadProperties: vi.fn().mockReturnValue(of([])),
      loadTags: vi.fn().mockReturnValue(of([])),
      resetReferenceData: vi.fn(),
      markAccessDenied: denyOn403,
      getMe: vi.fn().mockReturnValue(of(null)),
      selectFolder: vi.fn(),
      selectTab: vi.fn().mockImplementation((t: string) => (stateStub.currentFilters = {...stateStub.currentFilters, tab: t})),
      currentFilters: {tab: 'open'},
      currentPagination: {},
    };
    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot()],
      providers: [
        {provide: Router, useValue: {url: '/adhoc-tasks', navigate: vi.fn()}},
        {provide: ActivatedRoute, useValue: routeStub},
        {provide: AppMenuStateService, useValue: {leftAppMenus$: of([]), getTitleByUrl: vi.fn().mockReturnValue('Adhoc')}},
        {provide: Store, useValue: {select: vi.fn().mockReturnValue(of({})), dispatch: vi.fn()}},
        {provide: MatDialog, useValue: {open: vi.fn(), afterAllClosed: EMPTY, openDialogs: []}},
        {provide: AdhocLiveService, useValue: fakeLive()},
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
        {provide: AdhocStateService, useValue: stateStub},
        {provide: BackendConfigurationPnAdhocService, useValue: {getTask: vi.fn()}},
        {provide: BackendConfigurationPnAdhocFoldersService, useValue: foldersServiceStub()},
      ],
      schemas: [NO_ERRORS_SCHEMA],
    }).overrideComponent(AdhocContainerComponent, {set: {imports: [CommonModule, TranslateModule], schemas: [NO_ERRORS_SCHEMA]}});
    // The component provides its own AdhocLiveService; the fake replaces it there too.
    TestBed.overrideProvider(AdhocLiveService, {useValue: fakeLive()});
    fixture = TestBed.createComponent(AdhocContainerComponent);
    detectChanges(fixture);
  }

  afterEach(() => fixture.destroy());

  it('tabs_showCounts_fromIndexResult', () => {
    render();

    expect(fixture.nativeElement.querySelector('.tabs[role="tablist"]')).not.toBeNull();
    expect(tab('open').textContent).toContain('Open tasks');
    expect(tab('open').querySelector('.adhoc-tab-count').textContent).toBe('4');
    expect(tab('done').querySelector('.adhoc-tab-count').textContent).toBe('2');
    expect(tab('archived').querySelector('.adhoc-tab-count').textContent).toBe('1');
    expect(tab('open').classList).toContain('tab--active');
    expect(tab('open').getAttribute('aria-selected')).toBe('true');
    expect(tab('open').getAttribute('tabindex')).toBe('0');
    expect(tab('done').getAttribute('tabindex')).toBe('-1');
  });

  it('tabs control the list region (tabpanel labelled by the active tab)', () => {
    render();
    expect(tab('open').getAttribute('aria-controls')).toBe('adhocTabPanel');
    const panel: HTMLElement = fixture.nativeElement.querySelector('#adhocTabPanel');
    expect(panel.getAttribute('role')).toBe('tabpanel');
    expect(panel.getAttribute('aria-labelledby')).toBe('adhocTab-open');
  });

  it('toDistributeBadge_onlyWhenCountAboveZero', () => {
    render();
    expect(fixture.nativeElement.querySelector('#adhocToDistributeBadge')).toBeNull();
    fixture.destroy();
    TestBed.resetTestingModule();

    render({entities: [], toDistributeCount: 3, openCount: 0, completedCount: 0, archivedCount: 0});
    const badge = fixture.nativeElement.querySelector('#adhocToDistributeBadge');
    expect(badge.textContent.trim()).toBe('3');
    expect(badge.classList).toContain('badge-error');
  });

  it('clickingATab_callsSelectTab', () => {
    render();

    tab('done').click();
    tab('open').click(); // after the click above, "done" is active; "open" is a change again
    expect(stateStub.selectTab).toHaveBeenNthCalledWith(1, 'done');
    expect(stateStub.selectTab).toHaveBeenNthCalledWith(2, 'open');

    tab('open').click(); // the active tab: no-op
    expect(stateStub.selectTab).toHaveBeenCalledTimes(2);
  });

  it('tabs_shownOnRules_hiddenOnAccessDenied', () => {
    render();
    routeStub.snapshot = {firstChild: {routeConfig: {path: 'rules'}}};
    detectChanges(fixture);
    expect(fixture.nativeElement.querySelector('#adhocTabs')).not.toBeNull();

    routeStub.snapshot = {firstChild: null};
    stateStub.accessDenied = true;
    detectChanges(fixture);
    expect(fixture.nativeElement.querySelector('#adhocTabs')).toBeNull();
  });

  it('arrowKeys_moveBetweenTabs', () => {
    render();

    tab('open').dispatchEvent(new KeyboardEvent('keydown', {key: 'ArrowRight', bubbles: true, cancelable: true}));
    expect(stateStub.selectTab).toHaveBeenLastCalledWith('done');
    detectChanges(fixture);
    expect(document.activeElement).toBe(tab('done'));

    tab('done').dispatchEvent(new KeyboardEvent('keydown', {key: 'Home', bubbles: true, cancelable: true}));
    expect(stateStub.selectTab).toHaveBeenLastCalledWith('toDistribute');

    tab('toDistribute').dispatchEvent(new KeyboardEvent('keydown', {key: 'ArrowLeft', bubbles: true, cancelable: true}));
    expect(stateStub.selectTab).toHaveBeenLastCalledWith('archived');
  });

  it('the header carries the bolt icon before the title', () => {
    render();
    const h2: HTMLElement = fixture.nativeElement.querySelector('h2');
    expect(h2.textContent).toContain('bolt');
    expect(h2.textContent).toContain('Adhoc');
  });
});

/** Task 7 (WS-N): the folder pane, page-local selection, bulk move and the folder operations. */
describe('AdhocContainerComponent — folder pane', () => {
  let fixture: ComponentFixture<AdhocContainerComponent>;
  let component: AdhocContainerComponent;
  let stateStub: any;
  let folders: any;
  let dialogSpy: any;
  let filters$: BehaviorSubject<any>;

  const FOLDERS = [
    {id: 1, name: 'Drift', parentId: null, depth: 1, sortOrder: 1024, openCount: 1, openCountInclSub: 3},
    {id: 2, name: 'Stalde', parentId: 1, depth: 2, sortOrder: 1024, openCount: 2, openCountInclSub: 2},
  ];

  function render(me: any = {role: 'owner'}, currentFilters: any = {tab: 'open', folderId: null, noFolder: false}): void {
    filters$ = new BehaviorSubject<any>(currentFilters);
    stateStub = {
      getTasks: vi.fn().mockReturnValue(of({success: true, model: {entities: [{id: 11}, {id: 12}], openCount: 2, completedCount: 0, archivedCount: 0}})),
      loadProperties: vi.fn().mockReturnValue(of([])),
      loadTags: vi.fn().mockReturnValue(of([])),
      resetReferenceData: vi.fn(),
      markAccessDenied: denyOn403,
      getMe: vi.fn().mockReturnValue(of(me)),
      selectFolder: vi.fn(),
      selectTab: vi.fn(),
      changePage: vi.fn(),
      getKpis: vi.fn().mockReturnValue(of({success: true, model: null})),
      currentFilters,
      currentPagination: {},
    };
    folders = foldersServiceStub();
    folders.getFolders.mockReturnValue(of({success: true, model: FOLDERS}));
    folders.getFolderSummary.mockReturnValue(of({success: true, model: {allOpenCount: 7, noFolderOpenCount: 4}}));
    dialogSpy = {open: vi.fn().mockReturnValue({afterClosed: () => of(true)}), afterAllClosed: EMPTY, openDialogs: []};

    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot()],
      providers: [
        {provide: Router, useValue: {url: '/adhoc-tasks', navigate: vi.fn()}},
        {provide: ActivatedRoute, useValue: {snapshot: {firstChild: null}}},
        {provide: AppMenuStateService, useValue: {leftAppMenus$: of([]), getTitleByUrl: vi.fn().mockReturnValue('Adhoc')}},
        {provide: Store, useValue: {select: vi.fn().mockReturnValue(filters$), dispatch: vi.fn()}},
        {provide: MatDialog, useValue: dialogSpy},
        {provide: AdhocLiveService, useValue: fakeLive()},
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
        {provide: AdhocStateService, useValue: stateStub},
        {provide: BackendConfigurationPnAdhocService, useValue: {getTask: vi.fn()}},
        {provide: BackendConfigurationPnAdhocFoldersService, useValue: folders},
      ],
      schemas: [NO_ERRORS_SCHEMA],
    }).overrideComponent(AdhocContainerComponent, {set: {imports: [CommonModule, TranslateModule], schemas: [NO_ERRORS_SCHEMA]}});
    // The component provides its own AdhocLiveService; the fake replaces it there too.
    TestBed.overrideProvider(AdhocLiveService, {useValue: fakeLive()});
    fixture = TestBed.createComponent(AdhocContainerComponent);
    component = fixture.componentInstance;
    detectChanges(fixture);
  }

  const tree = () => fixture.debugElement.query(By.css('app-adhoc-folder-tree'));
  const table = () => fixture.debugElement.query(By.css('app-adhoc-table'));
  const bulkBar = (): HTMLElement | null => fixture.nativeElement.querySelector('#adhocBulkBar');

  afterEach(() => fixture.destroy());

  it('folderPane_rendersWithTreeCounts', () => {
    render();

    expect(fixture.nativeElement.querySelector('#main-list-view').classList).toContain('adhoc-workspace');
    expect(tree().properties['folders']).toEqual(FOLDERS);
    expect(tree().properties['allCount']).toBe(7);
    expect(tree().properties['noFolderCount']).toBe(4);
    expect(component.bulkMoveItems.map((o) => o.id)).toEqual([0, 1, 2]);
    expect(component.bulkMoveItems[2].label).toBe('Drift › Stalde');
  });

  it('selectingAFolder_filtersTheList', () => {
    render();
    tree().triggerEventHandler('selectionChange', {folderId: 2, noFolder: false});
    expect(stateStub.selectFolder).toHaveBeenCalledWith({folderId: 2, noFolder: false});
  });

  it('selectingNoFolder_sendsNoFolder', () => {
    render();
    tree().triggerEventHandler('selectionChange', {folderId: null, noFolder: true});
    expect(stateStub.selectFolder).toHaveBeenCalledWith({folderId: null, noFolder: true});
  });

  it('folderLinkInRow_selectsThatFolder', () => {
    render();
    table().triggerEventHandler('folderLinkClick', 2);
    expect(stateStub.selectFolder).toHaveBeenCalledWith({folderId: 2, noFolder: false});
  });

  it('ownerRole_enforcementOff_showsManagementAndBulk', () => {
    render({role: 'owner'});
    expect(component.isLeader).toBe(true);
    expect(tree().properties['canManage']).toBe(true);
    expect(table().properties['canManage']).toBe(true);
    // Tag popup and area admin live in the filters row, which stays.
    expect(fixture.nativeElement.querySelector('app-adhoc-filters')).not.toBeNull();

    component.onSelectionChange(new Set([11]));
    detectChanges(fixture);
    expect(bulkBar()).not.toBeNull();
    expect(fixture.nativeElement.querySelector('#adhocBulkMoveSelect')).not.toBeNull();
  });

  it('employeeRole_treeReadOnly_noCheckboxes', () => {
    render({role: 'employee'});
    expect(component.isLeader).toBe(false);
    expect(tree().properties['canManage']).toBe(false);
    expect(table().properties['canManage']).toBe(false);

    component.onSelectionChange(new Set([11]));
    detectChanges(fixture);
    expect(bulkBar()).toBeNull();
  });

  it('meRefused_treeReadOnly_listStillShown', () => {
    render(null);
    expect(component.isLeader).toBe(false);
    expect(fixture.nativeElement.querySelector('#main-list-view')).not.toBeNull();
    expect(table()).not.toBeNull();
  });

  it('bulkMove_sendsSelectedIds_thenReloadsListAndTree', () => {
    render();
    component.onSelectionChange(new Set([11, 12]));
    stateStub.getTasks.mockClear();
    folders.getFolders.mockClear();

    component.onBulkMove(2);

    expect(folders.moveTasks).toHaveBeenCalledWith({taskIds: [11, 12], folderId: 2});
    expect(component.selectedTaskIds.size).toBe(0);
    expect(stateStub.getTasks).toHaveBeenCalledTimes(1);
    expect(folders.getFolders).toHaveBeenCalledTimes(1);

    component.onSelectionChange(new Set([11]));
    component.onBulkMove(0);
    expect(folders.moveTasks).toHaveBeenLastCalledWith({taskIds: [11], folderId: null});
  });

  it('bulkMove_serverRefusal_keepsSelection_noReload', () => {
    render();
    folders.moveTasks.mockReturnValue(of({success: false, message: 'Refused'}));
    component.onSelectionChange(new Set([11, 12]));
    stateStub.getTasks.mockClear();
    folders.getFolders.mockClear();

    component.onBulkMove(1);

    expect([...component.selectedTaskIds]).toEqual([11, 12]);
    expect(stateStub.getTasks).not.toHaveBeenCalled();
    expect(folders.getFolders).not.toHaveBeenCalled();
  });

  it('taskDrop_movesDraggedIds', () => {
    render();
    table().triggerEventHandler('rowDragStart', [11, 12]);
    detectChanges(fixture);
    expect(tree().properties['taskDragCount']).toBe(2);

    tree().triggerEventHandler('tasksDropped', {folderId: null});

    expect(folders.moveTasks).toHaveBeenCalledWith({taskIds: [11, 12], folderId: null});
    expect(component.draggedTaskIds).toEqual([]);
  });

  it('selection_clearsOnPageTabFilterOrFolderChange', () => {
    render();
    component.onSelectionChange(new Set([11]));
    component.onPaginationChanged({offset: 25, pageSize: 25, total: 60} as any);
    expect(component.selectedTaskIds.size).toBe(0);

    // Tab, filter and folder changes all go through the filters slice.
    for (const change of [{tab: 'done'}, {search: 'tag'}, {folderId: 2}]) {
      component.onSelectionChange(new Set([12]));
      filters$.next({...filters$.value, ...change});
      expect(component.selectedTaskIds.size).toBe(0);
    }

    // A bulk move afterwards carries only what is selected now.
    component.onSelectionChange(new Set([12]));
    component.onBulkMove(1);
    expect(folders.moveTasks).toHaveBeenLastCalledWith({taskIds: [12], folderId: 1});
  });

  it('deleteFolder_dryRunThenConfirmThenDelete', () => {
    render();
    folders.deleteFolder.mockImplementation((_id: number, dryRun?: boolean) =>
      of({success: true, model: {dryRun: !!dryRun, folderCount: 2, movedTaskCount: 3}}));
    folders.getFolders.mockClear();

    component.onDeleteFolder(FOLDERS[0] as any);

    expect(folders.deleteFolder).toHaveBeenNthCalledWith(1, 1, true);
    expect(dialogSpy.open.mock.lastCall[1].data).toEqual({name: 'Drift', folderCount: 2, movedTaskCount: 3});
    expect(folders.deleteFolder).toHaveBeenNthCalledWith(2, 1);
    expect(folders.getFolders).toHaveBeenCalled();
  });

  it('deleteFolder_cancel_deletesNothing', () => {
    render();
    dialogSpy.open.mockReturnValue({afterClosed: () => of(false)});

    component.onDeleteFolder(FOLDERS[0] as any);

    expect(folders.deleteFolder).toHaveBeenCalledTimes(1);
    expect(folders.deleteFolder).toHaveBeenCalledWith(1, true);
  });

  it('deletingTheSelectedFolder_fallsBackToAllTasks', () => {
    render({role: 'owner'}, {tab: 'open', folderId: 2, noFolder: false});
    expect(stateStub.selectFolder).not.toHaveBeenCalled();

    folders.getFolders.mockReturnValue(of({success: true, model: [FOLDERS[0]]}));
    folders.deleteFolder.mockReturnValue(of({success: true, model: {dryRun: false, folderCount: 1, movedTaskCount: 2}}));
    component.onDeleteFolder(FOLDERS[1] as any);

    expect(stateStub.selectFolder).toHaveBeenCalledWith({folderId: null, noFolder: false});
  });

  it('createRenameMove_callServiceThenReloadTree', () => {
    render();
    folders.getFolders.mockClear();

    tree().triggerEventHandler('createFolder', {name: 'Kontor', parentId: null});
    tree().triggerEventHandler('renameFolder', {id: 1, name: 'Drift nord'});
    tree().triggerEventHandler('moveFolder', {id: 2, parentId: null, beforeId: 1});

    expect(folders.createFolder).toHaveBeenCalledWith({name: 'Kontor', parentId: null});
    expect(folders.renameFolder).toHaveBeenCalledWith(1, 'Drift nord');
    expect(folders.moveFolder).toHaveBeenCalledWith(2, {parentId: null, beforeId: 1});
    expect(folders.getFolders).toHaveBeenCalledTimes(3);
  });

  it('a refused folder operation reloads nothing', () => {
    render();
    folders.renameFolder.mockReturnValue(of({success: false, message: 'Refused'}));
    folders.getFolders.mockClear();

    component.onRenameFolder({id: 1, name: 'Drift nord'});

    expect(folders.getFolders).not.toHaveBeenCalled();
  });

  it('a 403 from the folder calls shows the no-access state', () => {
    render();
    folders.createFolder.mockReturnValue(throwError(() => new HttpErrorResponse({status: 403})));

    component.onCreateFolder({name: 'Kontor', parentId: null});

    expect(stateStub.accessDenied).toBe(true);
  });

  it('a newer list request cancels the one still in flight', () => {
    render();
    const first$ = new Subject<any>();
    stateStub.getTasks.mockReturnValueOnce(first$).mockReturnValueOnce(of({success: true, model: {entities: [{id: 99}], openCount: 1, completedCount: 0, archivedCount: 0}}));

    component.updateTable();
    component.updateTable();
    first$.next({success: true, model: {entities: [{id: 1}], openCount: 1, completedCount: 0, archivedCount: 0}});

    expect(component.tasks).toEqual([{id: 99}]);
  });

  it('the "Uden mappe" bulk option follows a language change', () => {
    render();
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', {'No folder': 'Uden mappe'});
    translate.use('da');
    expect(component.bulkMoveItems[0]).toEqual({id: 0, label: 'Uden mappe', depth: 0});
  });

  it('refresh_reloadsTree', () => {
    render();
    folders.getFolders.mockClear();
    folders.getFolderSummary.mockClear();

    component.refresh();

    expect(folders.getFolders).toHaveBeenCalledTimes(1);
    expect(folders.getFolderSummary).toHaveBeenCalledTimes(1);
  });
});

describe('AdhocContainerComponent — KPI tiles (WS-U)', () => {
  let fixture: ComponentFixture<AdhocContainerComponent>;
  let component: AdhocContainerComponent;
  let stateStub: any;
  let me$: Subject<any>;

  const kpis = {
    open: 7, urgentOpen: 3, overdueOpen: 2, doneInPeriod: 12, doneLast7Days: 5,
    onTimeRate: [{isoYear: 2026, isoWeek: 49, doneWithDeadline: 7, doneOnTime: 6}],
    moduleStatus: 'requiresAction',
  };
  const tasksResult = {success: true, model: {entities: [{id: 11}], openCount: 1, completedCount: 0, archivedCount: 0}};

  /** `me` answers after init, as over HTTP: the first list load runs before the role is known. */
  function render(): void {
    me$ = new Subject<any>();
    stateStub = {
      getTasks: vi.fn().mockReturnValue(of(tasksResult)),
      getKpis: vi.fn().mockReturnValue(of({success: true, model: kpis})),
      loadProperties: vi.fn().mockReturnValue(of([])),
      loadTags: vi.fn().mockReturnValue(of([])),
      resetReferenceData: vi.fn(),
      markAccessDenied: denyOn403,
      getMe: vi.fn().mockReturnValue(me$),
      selectFolder: vi.fn(),
      selectTab: vi.fn(),
      changePage: vi.fn(),
      currentFilters: {tab: 'open', folderId: null, noFolder: false},
      currentPagination: {},
    };

    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot()],
      providers: [
        {provide: Router, useValue: {url: '/adhoc-tasks', navigate: vi.fn()}},
        {provide: ActivatedRoute, useValue: {snapshot: {firstChild: null}}},
        {provide: AppMenuStateService, useValue: {leftAppMenus$: of([]), getTitleByUrl: vi.fn().mockReturnValue('Adhoc')}},
        {provide: Store, useValue: {select: vi.fn().mockReturnValue(of({})), dispatch: vi.fn()}},
        {provide: MatDialog, useValue: {open: vi.fn(), afterAllClosed: EMPTY, openDialogs: []}},
        {provide: AdhocLiveService, useValue: fakeLive()},
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
        {provide: AdhocStateService, useValue: stateStub},
        {provide: BackendConfigurationPnAdhocService, useValue: {getTask: vi.fn()}},
        {provide: BackendConfigurationPnAdhocFoldersService, useValue: foldersServiceStub()},
      ],
      schemas: [NO_ERRORS_SCHEMA],
    }).overrideComponent(AdhocContainerComponent, {set: {imports: [CommonModule, TranslateModule], schemas: [NO_ERRORS_SCHEMA]}});
    // The component provides its own AdhocLiveService; the fake replaces it there too.
    TestBed.overrideProvider(AdhocLiveService, {useValue: fakeLive()});
    fixture = TestBed.createComponent(AdhocContainerComponent);
    component = fixture.componentInstance;
    detectChanges(fixture);
  }

  function answerMe(role: string): void {
    me$.next({role});
    detectChanges(fixture);
  }

  const tiles = (): HTMLElement | null => fixture.nativeElement.querySelector('.adhoc-center > app-adhoc-kpi-tiles:first-child');

  afterEach(() => fixture.destroy());

  it('a leader on their own property: the tiles load once and render first in .adhoc-center', () => {
    render();
    expect(stateStub.getKpis).not.toHaveBeenCalled();
    expect(tiles()).toBeNull();

    answerMe('leader');

    expect(stateStub.getKpis).toHaveBeenCalledTimes(1);
    expect(component.kpiState).toBe('ready');
    expect(component.kpis).toEqual(kpis);
    expect(tiles()).not.toBeNull();
  });

  it.each(['owner', 'adhoc'])('%s users get the tiles too', (role) => {
    render();
    answerMe(role);
    expect(stateStub.getKpis).toHaveBeenCalledTimes(1);
    expect(tiles()).not.toBeNull();
  });

  it('an employee: no tiles and no KPI call, also on reloads', () => {
    render();
    answerMe('employee');
    component.updateTable();
    detectChanges(fixture);

    expect(stateStub.getKpis).not.toHaveBeenCalled();
    expect(tiles()).toBeNull();
    expect(component.tasks).toEqual([{id: 11}]);
  });

  it('a refused me (not 403): no tiles and no KPI call', () => {
    render();
    me$.error(new HttpErrorResponse({status: 500}));
    detectChanges(fixture);

    expect(stateStub.getKpis).not.toHaveBeenCalled();
    expect(tiles()).toBeNull();
  });

  it('every list reload reloads the tiles', () => {
    render();
    answerMe('leader');
    component.updateTable();
    expect(stateStub.getKpis).toHaveBeenCalledTimes(2);
  });

  it('a late reply for the old property never overwrites the newest', () => {
    render();
    answerMe('leader');
    const first = new Subject<any>();
    const second = new Subject<any>();
    stateStub.getKpis.mockReturnValueOnce(first).mockReturnValueOnce(second);

    component.updateTable();
    component.updateTable();
    second.next({success: true, model: {...kpis, open: 2}});
    first.next({success: true, model: {...kpis, open: 9}});

    expect(component.kpis?.open).toBe(2);
  });

  it('a reload keeps the previous numbers while loading', () => {
    render();
    answerMe('leader');
    const pending = new Subject<any>();
    stateStub.getKpis.mockReturnValueOnce(pending);

    component.updateTable();

    expect(component.kpiState).toBe('loading');
    expect(component.kpis).toEqual(kpis);
  });

  it('a call that completes without an answer (the host interceptor ending a read quietly) shows the error line', () => {
    render();
    answerMe('leader');
    stateStub.getKpis.mockReturnValueOnce(EMPTY);

    component.updateTable();
    detectChanges(fixture);

    expect(component.kpiState).toBe('error');
    expect(component.kpis).toBeNull();
    expect(component.accessDenied).toBe(false);
  });

  it('a property switch never shows the old property\'s numbers while the new ones load', () => {
    render();
    answerMe('leader');
    expect(component.kpis).toEqual(kpis);
    const pending = new Subject<any>();
    stateStub.getKpis.mockReturnValueOnce(pending);
    stateStub.currentFilters = {...stateStub.currentFilters, propertyId: 5};

    component.updateTable();

    expect(component.kpiState).toBe('loading');
    expect(component.kpis).toBeNull();
    pending.next({success: true, model: {...kpis, open: 4}});
    expect(component.kpis?.open).toBe(4);
    expect(component.kpiState).toBe('ready');
  });

  it('success:false and HTTP 500/404 set the error state and leave the list and access alone', () => {
    render();
    stateStub.getKpis.mockReturnValueOnce(of({success: false, message: 'x'}));
    answerMe('leader');
    expect(component.kpiState).toBe('error');
    expect(component.kpis).toBeNull();

    for (const status of [500, 404]) {
      stateStub.getKpis.mockReturnValueOnce(throwError(() => new HttpErrorResponse({status})));
      component.updateTable();
      detectChanges(fixture);
      expect(component.kpiState).toBe('error');
    }
    expect(component.accessDenied).toBe(false);
    expect(stateStub.accessDenied).toBeUndefined();
    expect(component.tasks).toEqual([{id: 11}]);
    expect(fixture.nativeElement.querySelector('#main-list-view')).not.toBeNull();
  });

  it('a leader on a property where they are not a leader (403): the neutral state, the page stays usable', () => {
    render();
    answerMe('leader');
    stateStub.getKpis.mockReturnValueOnce(throwError(() => new HttpErrorResponse({status: 403})));

    component.updateTable();
    detectChanges(fixture);

    expect(component.kpiState).toBe('noScope');
    expect(component.kpis).toBeNull();
    expect(component.accessDenied).toBe(false);
    expect(stateStub.accessDenied).toBeUndefined();
    expect(fixture.nativeElement.querySelector('#main-list-view')).not.toBeNull();
    expect(tiles()).not.toBeNull();

    // Back on an own property, the tiles return.
    component.updateTable();
    expect(component.kpiState).toBe('ready');
    expect(component.kpis).toEqual(kpis);
  });
});
