import {CommonModule} from '@angular/common';
import {describe, it, expect, beforeEach, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
// The real component graph reaches host eform-cases -> ng-gallery, which throws
// "Cannot access 'GalleryItemComponent' before initialization" under the Angular
// test builder; the gallery is not under test, so stub the package.
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));
import {of, Subject, throwError} from 'rxjs';
import {HttpErrorResponse} from '@angular/common/http';
import {NO_ERRORS_SCHEMA} from '@angular/core';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule} from '@ngx-translate/core';
import {Router, ActivatedRoute} from '@angular/router';
import {Store} from '@ngrx/store';
import {MatDialog} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {AppMenuStateService} from 'src/app/common/store';
import {BackendConfigurationPnAdhocService} from '../../../../services';
import {AdhocStateService} from '../store';
import {AdhocContainerComponent, AdhocViewMode} from './adhoc-container.component';
import {detectChanges} from '../../../../testing/detect-changes';
import {AdhocHistoryComponent} from '../adhoc-history/adhoc-history.component';

/**
 * Spy-provider unit test for `AdhocContainerComponent`. Authored, not run -
 * jest runs from the host frontend only (repo convention).
 *
 * Uses TestBed.runInInjectionContext rather than the `new Component(...)`
 * idiom of adhoc-history.component.spec.ts, because this component uses
 * inject() field injection and has no constructor.
 */
describe('AdhocContainerComponent', () => {
  let adhocServiceSpy: any;
  let dialogSpy: any;
  let adhocStateServiceSpy: any;
  let component: AdhocContainerComponent;

  function buildComponent(): AdhocContainerComponent {
    adhocServiceSpy = {getTask: vi.fn()};
    dialogSpy = {open: vi.fn().mockReturnValue({afterClosed: () => of(false)})};
    adhocStateServiceSpy = {
      getTasks: vi.fn().mockReturnValue(of({success: true, model: {entities: [], openCount: 0, completedCount: 0, archivedCount: 0}})),
      loadProperties: vi.fn().mockReturnValue(of([])),
      loadTags: vi.fn().mockReturnValue(of([])),
      resetReferenceData: vi.fn(),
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
        // dialogConfigHelper reads overlay.scrollStrategies.reposition().
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
        {provide: AdhocStateService, useValue: adhocStateServiceSpy},
        {provide: BackendConfigurationPnAdhocService, useValue: adhocServiceSpy},
      ],
    });

    return TestBed.runInInjectionContext(() => new AdhocContainerComponent());
  }

  beforeEach(() => {
    component = buildComponent();
  });

  it('onViewTask refetches the task by id and opens the drawer with the fresh model', () => {
    const fresh = {id: 42, title: 'Fix roof', photos: [{id: 9, contentType: 'image/jpeg'}]};
    adhocServiceSpy.getTask.mockReturnValue(of({success: true, model: fresh}));

    component.onViewTask({id: 42, title: 'stale', photos: []} as any);

    expect(adhocServiceSpy.getTask).toHaveBeenCalledWith(42);
    const openArgs = dialogSpy.open.mock.lastCall;
    expect(openArgs[1].data.mode).toBe('view');
    expect(openArgs[1].data.task).toBe(fresh);
  });

  it('onEditTask refetches the task by id and opens the drawer in edit mode', () => {
    const fresh = {id: 42, title: 'Fix roof', photos: []};
    adhocServiceSpy.getTask.mockReturnValue(of({success: true, model: fresh}));

    component.onEditTask({id: 42, title: 'stale', photos: []} as any);

    expect(adhocServiceSpy.getTask).toHaveBeenCalledWith(42);
    const openArgs = dialogSpy.open.mock.lastCall;
    expect(openArgs[1].data.mode).toBe('edit');
    expect(openArgs[1].data.task).toBe(fresh);
  });

  it('does not open the drawer when the refetch fails', () => {
    adhocServiceSpy.getTask.mockReturnValue(of({success: false, model: null}));

    component.onViewTask({id: 42} as any);

    expect(dialogSpy.open).not.toHaveBeenCalled();
  });

  // The stale photoIds the drawer would otherwise submit are what
  // ReconcilePhotosAsync soft-deletes by omission, so the copy flow must keep
  // using the copy endpoint's own fresh response rather than refetching.
  it('onCopyTask still opens the drawer with the copy modal result, without refetching', () => {
    const copied = {id: 99, title: 'Fix roof (copy)'};
    dialogSpy.open
      .mockReturnValueOnce({afterClosed: () => of(copied)})
      .mockReturnValueOnce({afterClosed: () => of(true)});

    component.onCopyTask({id: 42, title: 'Fix roof'} as any);

    expect(adhocServiceSpy.getTask).not.toHaveBeenCalled();
    const drawerArgs = dialogSpy.open.mock.calls[1];
    expect(drawerArgs[1].data.mode).toBe('edit');
    expect(drawerArgs[1].data.task).toBe(copied);
  });

  // #1379 refresh button.
  describe('refresh', () => {
    const indexResult = (openCount: number) =>
      ({success: true, model: {entities: [{id: 7}], openCount, completedCount: 2, archivedCount: 3}});

    const landOnHistory = (): void => {
      // The stub's snapshot is a plain object, so the route can be moved in place.
      (TestBed.inject(ActivatedRoute) as any).snapshot.firstChild = {routeConfig: {path: 'history'}};
    };

    const historyStub = (updateTable: () => any): AdhocHistoryComponent => {
      const history = Object.create(AdhocHistoryComponent.prototype) as AdhocHistoryComponent;
      history.updateTable = vi.fn(updateTable);
      return history;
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

    it('on Historik reloads the routed history component, not the list', () => {
      landOnHistory();
      const history$ = new Subject<any>();
      const history = historyStub(() => history$.subscribe());
      component.onOutletActivate(history);

      component.refresh();

      expect(history.updateTable).toHaveBeenCalledTimes(1);
      expect(adhocStateServiceSpy.getTasks).not.toHaveBeenCalled();
      expect(component.refreshing).toBe(true);
      history$.complete();
      expect(component.refreshing).toBe(false);
    });

    it('does nothing on Historik once the history component is deactivated', () => {
      landOnHistory();
      const history = historyStub(() => of(null).subscribe());
      component.onOutletActivate(history);
      component.onOutletDeactivate();

      component.refresh();

      expect(history.updateTable).not.toHaveBeenCalled();
      expect(component.refreshing).toBe(false);
    });
  });
});

/**
 * The Overblik/Historik switcher: the workspace `.segmented` radiogroup whose
 * checked option is derived from the route and whose click/arrow keys
 * navigate. Rendered through TestBed; the filters, table, pagination and
 * router-outlet are unknown elements under NO_ERRORS_SCHEMA.
 */
describe('AdhocContainerComponent — view switcher', () => {
  let fixture: ComponentFixture<AdhocContainerComponent>;
  let routerSpy: {url: string; navigate: Mock};
  let routeStub: {snapshot: {firstChild: any}};

  const group = (): HTMLElement => fixture.nativeElement.querySelector('.segmented[role="radiogroup"]');

  const option = (view: AdhocViewMode): HTMLButtonElement =>
    fixture.nativeElement.querySelector(`#backend-configuration-pn-adhoc-view-${view}`);

  /** Simulates the router landing on a URL: the snapshot is replaced, as on any navigation. */
  const landOn = (view: AdhocViewMode): void => {
    routeStub.snapshot = {firstChild: view === 'history' ? {routeConfig: {path: 'history'}} : null};
    detectChanges(fixture);
  };

  const press = (view: AdhocViewMode, key: string): void => {
    option(view).dispatchEvent(new KeyboardEvent('keydown', {key, bubbles: true, cancelable: true}));
    detectChanges(fixture);
  };

  /** Exactly `view` is checked: aria-checked, .active and the roving tabindex agree. */
  const expectChecked = (view: AdhocViewMode): void => {
    const other: AdhocViewMode = view === 'list' ? 'history' : 'list';
    expect(option(view).getAttribute('aria-checked')).toBe('true');
    expect(option(other).getAttribute('aria-checked')).toBe('false');
    expect(option(view).classList).toContain('active');
    expect(option(other).classList).not.toContain('active');
    expect(option(view).getAttribute('tabindex')).toBe('0');
    expect(option(other).getAttribute('tabindex')).toBe('-1');
  };

  beforeEach(() => {
    routerSpy = {url: '/adhoc-tasks', navigate: vi.fn().mockResolvedValue(true)};
    routeStub = {snapshot: {firstChild: null}};

    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot()],
      providers: [
        {provide: Router, useValue: routerSpy},
        {provide: ActivatedRoute, useValue: routeStub},
        {provide: AppMenuStateService, useValue: {leftAppMenus$: of([]), getTitleByUrl: vi.fn().mockReturnValue('Adhoc')}},
        {provide: Store, useValue: {select: vi.fn().mockReturnValue(of({})), dispatch: vi.fn()}},
        {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
        {
          provide: AdhocStateService,
          useValue: {
            getTasks: vi.fn().mockReturnValue(of({success: true, model: {entities: [], openCount: 0, completedCount: 0, archivedCount: 0}})),
            loadProperties: vi.fn().mockReturnValue(of([])),
            loadTags: vi.fn().mockReturnValue(of([])),
            resetReferenceData: vi.fn(),
            currentFilters: {tab: 'open'},
            currentPagination: {},
          },
        },
        {provide: BackendConfigurationPnAdhocService, useValue: {getTask: vi.fn()}},
      ],
      schemas: [NO_ERRORS_SCHEMA],
    }).overrideComponent(AdhocContainerComponent, {set: {imports: [CommonModule, TranslateModule], schemas: [NO_ERRORS_SCHEMA]}});

    fixture = TestBed.createComponent(AdhocContainerComponent);
    detectChanges(fixture);
  });

  afterEach(() => {
    fixture.destroy();
  });

  it('renders a .segmented radiogroup with role=radio buttons carrying the ids', () => {
    expect(group()).toBeTruthy();
    expect(group().classList).toContain('segmented');
    for (const view of ['list', 'history'] as const) {
      expect(option(view).tagName.toLowerCase()).toBe('button');
      expect(option(view).getAttribute('role')).toBe('radio');
    }
  });

  it('checks Overblik on the list route', () => {
    expectChecked('list');
  });

  it('follows the route in both directions (a click, or browser back/forward)', () => {
    landOn('history');
    expectChecked('history');

    landOn('list');
    expectChecked('list');
  });

  it('clicking Historik navigates to the history child route', () => {
    option('history').click();
    detectChanges(fixture);

    expect(routerSpy.navigate).toHaveBeenCalledTimes(1);
    expect(routerSpy.navigate).toHaveBeenCalledWith(['history'], {relativeTo: routeStub});
  });

  it('clicking Overblik from Historik navigates back to the container route', () => {
    landOn('history');

    option('list').click();
    detectChanges(fixture);

    expect(routerSpy.navigate).toHaveBeenCalledTimes(1);
    expect(routerSpy.navigate).toHaveBeenCalledWith(['./'], {relativeTo: routeStub});
  });

  it('re-clicking the already-checked Overblik does not navigate', () => {
    option('list').click();
    detectChanges(fixture);

    expect(routerSpy.navigate).not.toHaveBeenCalled();
  });

  it('ArrowRight on Overblik navigates to Historik; ArrowLeft on Historik back (wrapping)', () => {
    press('list', 'ArrowRight');
    expect(routerSpy.navigate).toHaveBeenLastCalledWith(['history'], {relativeTo: routeStub});

    landOn('history');
    press('history', 'ArrowLeft');
    expect(routerSpy.navigate).toHaveBeenLastCalledWith(['./'], {relativeTo: routeStub});

    routerSpy.navigate.mockClear();
    landOn('list');
    press('list', 'ArrowLeft'); // wraps to the last option
    expect(routerSpy.navigate).toHaveBeenLastCalledWith(['history'], {relativeTo: routeStub});
  });

  it('Home/End select the first/last option; other keys do nothing', () => {
    landOn('history');
    press('history', 'Home');
    expect(routerSpy.navigate).toHaveBeenLastCalledWith(['./'], {relativeTo: routeStub});

    routerSpy.navigate.mockClear();
    press('history', 'End'); // already the last, checked option
    press('list', 'a');
    expect(routerSpy.navigate).not.toHaveBeenCalled();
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
        {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
        {
          provide: AdhocStateService,
          useValue: {
            getTasks,
            loadProperties,
            loadTags,
            resetReferenceData: vi.fn(),
            currentFilters: {tab: 'open'},
            currentPagination: {},
          },
        },
        {provide: BackendConfigurationPnAdhocService, useValue: {getTask: vi.fn()}},
      ],
      schemas: [NO_ERRORS_SCHEMA],
    }).overrideComponent(AdhocContainerComponent, {set: {imports: [CommonModule, TranslateModule], schemas: [NO_ERRORS_SCHEMA]}});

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
        {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
        {provide: AdhocStateService, useValue: stateStub},
        {provide: BackendConfigurationPnAdhocService, useValue: {getTask: vi.fn()}},
      ],
      schemas: [NO_ERRORS_SCHEMA],
    }).overrideComponent(AdhocContainerComponent, {set: {imports: [CommonModule, TranslateModule], schemas: [NO_ERRORS_SCHEMA]}});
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

  it('tabs_hiddenOnHistoryAndOnAccessDenied', () => {
    render();
    routeStub.snapshot = {firstChild: {routeConfig: {path: 'history'}}};
    detectChanges(fixture);
    expect(fixture.nativeElement.querySelector('#adhocTabs')).toBeNull();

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
