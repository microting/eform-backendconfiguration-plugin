import {afterEach, describe, expect, it, vi} from 'vitest';
// ng2-pdf-viewer assigns to the pdfjs-dist module namespace when it loads, which
// throws under the unit-test builder (ESM namespaces are not extensible); the document panel imports it.
// No spec renders a PDF.
vi.mock('ng2-pdf-viewer', () => ({PdfViewerModule: class {}, PdfViewerComponent: class {}}));
import {TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {Store} from '@ngrx/store';
import {TranslateModule} from '@ngx-translate/core';
import {ToastrService} from 'ngx-toastr';
import {BehaviorSubject, Observable, Subject, of} from 'rxjs';
import {AppMenuStateService} from 'src/app/common/store';
import {ArchiveFolderModel} from '../../../../models';
import {
  BackendConfigurationPnArchiveFoldersService,
  BackendConfigurationPnFilesService,
  BackendConfigurationPnFileTagsService,
  BackendConfigurationPnPropertiesService,
  BackendConfigurationPnWorkerTagsService,
} from '../../../../services';
import {filesSelectFolder, selectFilesFilters} from '../../../../state';
import {ArchiveCapabilitiesService} from '../../services/archive-capabilities.service';
import {ArchiveMoveFlowService} from '../../services/archive-move-flow.service';
import {FilesStateService} from '../../store';
import {FilesContainerComponent} from './files-container.component';

function folder(id: number, extra: Partial<ArchiveFolderModel> = {}): ArchiveFolderModel {
  return {id, name: `Mappe ${id}`, parentId: null, isDefault: false, count: 0, readGroups: [], ownGroups: false,
    restricted: false, ...extra};
}

const FOLDERS = [folder(1, {isDefault: true}), folder(7)];

/** One listed page: file 42 is on a later page of folder 7. */
function page(ids: number[]) {
  return {success: true, message: '', model: {total: 60, entities: ids.map(id => ({id, fileName: `f${id}.pdf`}))}};
}

describe('FilesContainerComponent ?file deep link (ruling R-8)', () => {
  let folders$: Subject<unknown>;
  let files$: Subject<unknown>[];
  let filesService: {getFile: ReturnType<typeof vi.fn>};
  let store: {select: ReturnType<typeof vi.fn>; dispatch: ReturnType<typeof vi.fn>};

  afterEach(() => vi.restoreAllMocks());

  function create(queryParams: Record<string, string>,
                  file: Observable<unknown> = of({success: true, message: '', model: {id: 42, folderId: 7}})): FilesContainerComponent {
    folders$ = new Subject();
    files$ = [];
    // The store as the reducer keeps it: a folder selection is what the next list reads.
    const filters$ = new BehaviorSubject({propertyIds: [], folderId: 1, nameFilter: '', needsDateCheck: false,
      dateRange: {dateFrom: null, dateTo: null}});
    store = {
      select: vi.fn(selector => selector === selectFilesFilters ? filters$ : of({sort: 'Id', isSortDsc: false})),
      dispatch: vi.fn(action => {
        if (action.type === filesSelectFolder.type) {
          filters$.next({...filters$.value, folderId: action.payload});
        }
      }),
    };
    filesService = {getFile: vi.fn(() => file)};
    const filesState = {
      getFiles: vi.fn(() => {
        const answer = new Subject<unknown>();
        files$.push(answer);
        return answer;
      }),
      getDateCheckCount: vi.fn(() => of(0)),
      onSortTable: vi.fn(),
    };
    TestBed.configureTestingModule({
      imports: [FilesContainerComponent, TranslateModule.forRoot()],
      providers: [
        {provide: Store, useValue: store},
        {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: FilesStateService, useValue: filesState},
        {provide: BackendConfigurationPnFileTagsService, useValue: {getTags: () => of({success: true, model: []})}},
        {provide: ToastrService, useValue: {info: vi.fn()}},
        {provide: BackendConfigurationPnFilesService, useValue: filesService},
        {provide: BackendConfigurationPnArchiveFoldersService, useValue: {getFolders: vi.fn(() => folders$)}},
        {provide: BackendConfigurationPnPropertiesService,
          useValue: {getAllPropertiesDictionary: () => of({success: true, model: []})}},
        {provide: BackendConfigurationPnWorkerTagsService, useValue: {getWorkerTags: () => of({success: true, model: []})}},
        {provide: ArchiveMoveFlowService, useValue: {}},
        {provide: Router, useValue: {url: '/plugins/backend-configuration-pn/files'}},
        {provide: AppMenuStateService, useValue: {leftAppMenus$: of([]), getTitleByUrl: () => 'Arkiv'}},
        {provide: ArchiveCapabilitiesService, useValue: {
          capabilities$: of({canManage: false, canDelete: false}), load: () => of({canManage: false, canDelete: false}),
        }},
        {provide: ActivatedRoute, useValue: {snapshot: {queryParamMap: convertToParamMap(queryParams)}}},
      ],
    });
    // The page's template is not under test here: only what ngOnInit asks for and what it opens.
    TestBed.overrideComponent(FilesContainerComponent, {set: {template: '', imports: []}});
    const component = TestBed.createComponent(FilesContainerComponent).componentInstance;
    component.ngOnInit();
    return component;
  }

  it('for ?file=42 fetches file 42 once, selects its folder and opens its panel even when it is not on the first list page', () => {
    const component = create({folderId: '7', file: '42'});

    expect(filesService.getFile.mock.calls).toEqual([[42]]);
    expect(store.dispatch.mock.calls.filter(([a]) => a.type === filesSelectFolder.type))
      .toEqual([[filesSelectFolder(7)]]);
    expect(component.selectedFolderId).toBe(7);
    expect(component.currentFileId).toBe(42);

    // The tree and the lists answer afterwards; file 42 is on none of the listed pages, and stays open.
    folders$.next({success: true, message: '', model: FOLDERS});
    for (const answer of files$) {
      answer.next(page([1, 2, 3]));
    }
    expect(component.currentFileId).toBe(42);
    expect(filesService.getFile).toHaveBeenCalledTimes(1);

    // Closing it, or opening another row, works as today.
    component.openFile({id: 2} as any);
    expect(component.currentFileId).toBe(2);
  });

  it('opens nothing for a file the caller cannot read (the host completes the 404 without a value)', () => {
    const component = create({file: '42'}, of());

    expect(filesService.getFile.mock.calls).toEqual([[42]]);
    expect(store.dispatch).not.toHaveBeenCalled();
    expect(component.currentFileId).toBeNull();
  });

  it('shows the deep-linked folder\'s rows when the default folder\'s older list answers last', () => {
    const file$ = new Subject<unknown>();
    const component = create({file: '42'}, file$);

    // refresh() lists the default folder; then the file arrives and folder 7 is listed. The older answer comes last.
    folders$.next({success: true, message: '', model: FOLDERS});
    file$.next({success: true, message: '', model: {id: 42, folderId: 7}});
    expect(files$).toHaveLength(2);
    files$[1].next(page([70, 71]));
    files$[0].next(page([1, 2, 3]));

    expect(component.selectedFolderId).toBe(7);
    expect(component.files.entities.map(f => f.id)).toEqual([70, 71]);
    expect(component.currentFileId).toBe(42);
  });

  it('without ?file applies every list answer as today, the last to arrive winning', () => {
    const component = create({});
    folders$.next({success: true, message: '', model: FOLDERS});
    component.selectFolder(7);
    expect(files$).toHaveLength(2);
    files$[1].next(page([70, 71]));
    files$[0].next(page([1, 2, 3]));

    expect(component.files.entities.map(f => f.id)).toEqual([1, 2, 3]);
  });

  it('without ?file makes no getFile call and dispatches no extra folder selection: the same calls as today', () => {
    const component = create({});

    expect(filesService.getFile).not.toHaveBeenCalled();
    folders$.next({success: true, message: '', model: FOLDERS});
    for (const answer of files$) {
      answer.next(page([1, 2, 3]));
    }
    // Folder 1 is in the tree, so today's refresh selects nothing, and nothing opens.
    expect(store.dispatch).not.toHaveBeenCalled();
    expect(component.currentFileId).toBeNull();
    expect(files$).toHaveLength(1);
  });
});
