import {describe, it, expect, vi, afterEach} from 'vitest';
// The real component graph reaches host eform-cases -> ng-gallery, which throws under the Angular test builder; the
// gallery is not under test, so stub the package (as adhoc-container.component.spec.ts does).
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));
import {EMPTY, of, Subject} from 'rxjs';
import {TestBed} from '@angular/core/testing';
import {TranslateModule} from '@ngx-translate/core';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {Store} from '@ngrx/store';
import {MatDialog} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {AppMenuStateService} from 'src/app/common/store';
import {BackendConfigurationPnAdhocFoldersService, BackendConfigurationPnAdhocService} from '../../../../services';
import {AdhocStateService} from '../store';
import {AdhocContainerComponent} from './adhoc-container.component';
import {AdhocLiveService} from '../../services/adhoc-live.service';

/** The page's live hub as the specs see it: never live, no hints (adhoc-container.live.spec.ts covers the wiring). */
const fakeLive = () => ({hints$: new Subject<never>(), liveChanged$: new Subject<boolean>(), isLive: false, follow: vi.fn()});

/** "Åbn i Adhoc" in Compliance (ny) › Status links here with ?task=<id>. */
describe('AdhocContainerComponent deep link', () => {
  afterEach(() => vi.restoreAllMocks());

  function build(queryParams: Record<string, string>): AdhocContainerComponent {
    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot()],
      providers: [
        {provide: Router, useValue: {url: '/adhoc', navigate: vi.fn()}},
        {provide: ActivatedRoute, useValue: {snapshot: {firstChild: null, queryParamMap: convertToParamMap(queryParams)}}},
        {provide: AppMenuStateService, useValue: {leftAppMenus$: of([]), getTitleByUrl: vi.fn().mockReturnValue('Adhoc')}},
        {provide: Store, useValue: {select: vi.fn().mockReturnValue(of({})), dispatch: vi.fn()}},
        {provide: MatDialog, useValue: {open: vi.fn(), afterAllClosed: EMPTY, openDialogs: []}},
        {provide: AdhocLiveService, useValue: fakeLive()},
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
        {provide: AdhocStateService, useValue: {
          getTasks: vi.fn().mockReturnValue(of({success: true, model: {entities: [], openCount: 0, completedCount: 0, archivedCount: 0}})),
          loadProperties: vi.fn().mockReturnValue(of([])),
          loadTags: vi.fn().mockReturnValue(of([])),
          resetReferenceData: vi.fn(),
          markAccessDenied: vi.fn().mockReturnValue(false),
          getMe: vi.fn().mockReturnValue(of(null)),
          selectFolder: vi.fn(),
          currentFilters: {tab: 'open'},
          currentPagination: {},
        }},
        {provide: BackendConfigurationPnAdhocService, useValue: {getTask: vi.fn()}},
        {provide: BackendConfigurationPnAdhocFoldersService, useValue: {
          getFolders: vi.fn().mockReturnValue(of({success: true, model: []})),
          getFolderSummary: vi.fn().mockReturnValue(of({success: true, model: {allOpenCount: 0, noFolderOpenCount: 0}})),
        }},
      ],
    });
    return TestBed.runInInjectionContext(() => new AdhocContainerComponent());
  }

  it('opens the task panel once for ?task=42 and does nothing without the parameter', () => {
    const linked = build({task: '42'});
    const open = vi.spyOn(linked, 'openPanel');
    linked.ngOnInit();
    expect(open).toHaveBeenCalledTimes(1);
    expect(open).toHaveBeenCalledWith(42);
    expect(linked.panel).toEqual({mode: 'edit', taskId: 42});
    linked.ngOnDestroy();

    for (const params of [{}, {task: 'abc'}, {task: '0'}, {task: '-3'}, {task: '4.5'}]) {
      TestBed.resetTestingModule();
      const plain = build(params);
      const none = vi.spyOn(plain, 'openPanel');
      plain.ngOnInit();
      expect(none).not.toHaveBeenCalled();
      expect(plain.panel).toBeNull();
      plain.ngOnDestroy();
    }
  });
});
