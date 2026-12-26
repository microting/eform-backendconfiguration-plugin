import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
// The real component graph reaches ng-gallery, which throws under the Angular test builder; stub the package.
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));
import {Pipe, PipeTransform} from '@angular/core';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {HttpErrorResponse} from '@angular/common/http';
import {Subject, of, throwError} from 'rxjs';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {ToastrService} from 'ngx-toastr';
import {MatDialog} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {Gallery} from 'ng-gallery';
import {Lightbox} from 'ng-gallery/lightbox';
import {AuthImagePipe} from 'src/app/common/pipes';
import {AdhocPanelPhotosComponent} from '../adhoc-panel-photos/adhoc-panel-photos.component';
import {AdhocMeModel, AdhocTaskModel, AdhocTaskStatus} from '../../../../models';
import {BackendConfigurationPnAdhocFoldersService, BackendConfigurationPnAdhocService} from '../../../../services';
import {AdhocStateService} from '../store';
import {detectChanges} from '../../../../testing/detect-changes';
import {AdhocTaskPanelComponent} from './adhoc-task-panel.component';

@Pipe({name: 'authImage'})
class StubAuthImagePipe implements PipeTransform {
  transform(): unknown {
    return of('');
  }
}

function panelTestTask(overrides: Partial<AdhocTaskModel> = {}): AdhocTaskModel {
  return {
    id: 7,
    createdByWorkerId: 300,
    createdByName: 'Jane Doe',
    createdAt: '2026-12-09T13:05:00Z',
    title: 'Skift pære',
    description: 'I laden',
    urgent: false,
    propertyId: 1,
    areaId: 10,
    tagIds: [5],
    photos: [{id: 50, contentType: 'image/png'}],
    visibleFrom: '2026-12-02T00:00:00Z',
    deadline: null,
    visibleReminder: true,
    deadlineReminder: true,
    deadlineReminderRepeat: 1,
    visibleReminderTimeMinutes: 420,
    deadlineReminderTimeMinutes: 540,
    executionRule: 1,
    assignedWorkerIds: [100],
    assignmentLog: [],
    completed: false,
    completedByWorkerId: null,
    completedAt: null,
    archived: false,
    archivedAt: null,
    comments: [],
    status: AdhocTaskStatus.New,
    editVersion: 4,
    groupIds: [],
    deadlineDate: '2026-12-10',
    deadlineTimeMinutes: null,
    folderId: null,
    events: [],
    ...overrides,
  };
}

const OWNER: AdhocMeModel = {
  actorKind: 1, siteId: null, userId: 1, name: 'John Smith', role: 'owner', propertyIds: [1], timeZone: 'Europe/Copenhagen',
};

/** Everything the panel injects, as spies; `render` builds it in edit mode on task 7 unless told otherwise. */
class PanelHarness {
  fixture: ComponentFixture<AdhocTaskPanelComponent>;
  component: AdhocTaskPanelComponent;
  state: any;
  service: any;
  folders: any;
  toastr: any;
  dialog: any;
  events = {closed: 0, changed: 0, openTask: [] as number[]};

  constructor(public me: AdhocMeModel | null = OWNER, public task: AdhocTaskModel = panelTestTask()) {
    this.state = {
      properties: [{id: 1, name: 'Example Farm A/S'}, {id: 2, name: 'Østergård'}],
      tags: [{id: 5, name: 'Vedligehold', isUserTag: false}, {id: 6, name: 'Reparation', isUserTag: false}],
      loadProperties: vi.fn().mockReturnValue(of([])),
      loadTags: vi.fn().mockReturnValue(of([])),
      getMe: vi.fn(() => of(this.me)),
      getAreasForProperty: vi.fn((id: number) => of(id === 1 ? [{id: 10, propertyId: 1, name: 'Stald 1'}] : [{id: 20, propertyId: 2, name: 'Lade'}])),
      getWorkersForProperty: vi.fn().mockReturnValue(of([
        {workerId: 100, displayName: 'Jane Doe', propertyIds: [1]},
        {workerId: 101, displayName: 'John Smith', propertyIds: [1]},
      ])),
      getGroupsForProperty: vi.fn().mockReturnValue(of([{id: 3, name: 'Teknik', memberSiteIds: [100]}])),
    };
    this.service = {
      getTask: vi.fn(() => of({success: true, model: this.task})),
      getTaskQuiet: vi.fn(() => of({success: true, model: this.task})),
      updateTask: vi.fn(),
      createTask: vi.fn(),
      dispatchTask: vi.fn(),
      archiveTask: vi.fn(),
      restoreTask: vi.fn(),
      deleteTask: vi.fn(),
      addComment: vi.fn(),
      createTag: vi.fn(),
      uploadPhoto: vi.fn(),
      removePhoto: vi.fn(),
      getPhotoBlob: vi.fn(),
      photoUrl: vi.fn((id: number) => `/photos/${id}`),
    };
    this.folders = {moveTasks: vi.fn().mockReturnValue(of({success: true, model: {moved: 1}}))};
    this.toastr = {error: vi.fn(), success: vi.fn()};
    this.dialog = {open: vi.fn().mockReturnValue({afterClosed: () => of(true)})};

    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot()],
      providers: [
        {provide: AdhocStateService, useValue: this.state},
        {provide: BackendConfigurationPnAdhocService, useValue: this.service},
        {provide: BackendConfigurationPnAdhocFoldersService, useValue: this.folders},
        {provide: ToastrService, useValue: this.toastr},
        {provide: MatDialog, useValue: this.dialog},
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
        {provide: Gallery, useValue: {ref: vi.fn().mockReturnValue({load: vi.fn()})}},
        {provide: Lightbox, useValue: {open: vi.fn()}},
      ],
    });
    TestBed.overrideComponent(AdhocPanelPhotosComponent, {
      remove: {imports: [AuthImagePipe]},
      add: {imports: [StubAuthImagePipe]},
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', {
      AdhocEventCreated: 'Oprettet af {{name}} {{at}}',
      AdhocEventEdited: 'Redigeret af {{name}} kl. {{time}}',
      AdhocEventDispatched: 'Udsendt af {{name}} kl. {{time}} til {{list}}',
      AdhocYou: 'dig',
      AdhocEditConflictKept: 'Opgaven er ændret af en anden. Dine ændringer er bevaret – gem igen for at gemme oven i den nye version.',
      AdhocToastDispatched: '"{{title}}" er fordelt til {{list}} med frist {{deadline}}.',
      AdhocToastDispatchedNoDeadline: '"{{title}}" er fordelt til {{list}}.',
      AdhocToastRedispatched: '"{{title}}" er sendt igen til {{list}}.',
      '"{{title}}" is in To distribute.': '"{{title}}" ligger i Til fordeling.',
      'Changes are not saved': 'Ændringer er ikke gemt',
      'You have not sent out the changes': 'Du har ikke udsendt ændringer',
    });
    translate.use('da');
  }

  render(inputs: {mode?: 'create' | 'edit'; taskId?: number | null; folders?: any[]; defaultFolderId?: number | null} = {}): this {
    this.fixture = TestBed.createComponent(AdhocTaskPanelComponent);
    this.component = this.fixture.componentInstance;
    this.fixture.componentRef.setInput('mode', inputs.mode ?? 'edit');
    this.fixture.componentRef.setInput('taskId', inputs.mode === 'create' ? null : inputs.taskId ?? this.task.id);
    this.fixture.componentRef.setInput('folders', inputs.folders ?? [
      {id: 11, name: 'Stalde', parentId: null, sortOrder: 0, depth: 1, openCount: 0, openCountInclSub: 0},
    ]);
    this.fixture.componentRef.setInput('defaultFolderId', inputs.defaultFolderId ?? null);
    this.component.closed.subscribe(() => this.events.closed++);
    this.component.changed.subscribe(() => this.events.changed++);
    this.component.openTask.subscribe((id) => this.events.openTask.push(id));
    this.detect();
    return this;
  }

  detect(): void {
    detectChanges(this.fixture);
  }

  /** NgModel applies [disabled] in a microtask. */
  async settle(): Promise<void> {
    await this.fixture.whenStable();
    this.detect();
  }

  q<T extends HTMLElement = HTMLElement>(sel: string): T | null {
    return this.fixture.nativeElement.querySelector(sel);
  }

  click(sel: string): void {
    const el = this.q<HTMLButtonElement>(sel);
    if (!el) {
      throw new Error(`no element ${sel}`);
    }
    el.click();
    this.detect();
  }

  type(sel: string, value: string): void {
    const input = this.q<HTMLInputElement>(sel);
    input.value = value;
    input.dispatchEvent(new Event('input'));
    this.detect();
  }

  destroy(): void {
    this.fixture?.destroy();
  }
}

describe('AdhocTaskPanelComponent (edit)', () => {
  let h: PanelHarness;

  afterEach(() => h?.destroy());

  describe('as owner', () => {
    beforeEach(() => {
      h = new PanelHarness();
    });

    it('open_loadsTaskById_andShowsCreatedByHeader', () => {
      h.render();
      expect(h.service.getTask).toHaveBeenCalledWith(7);
      expect(h.q('#adhocPanel').getAttribute('data-task-id')).toBe('7');
      expect(h.q('#adhocPanel').getAttribute('data-mode')).toBe('edit');
      expect(h.q('#adhocPanelHeader').textContent.trim()).toBe('Oprettet af Jane Doe 09.12 14.05');
    });

    it('fieldsInMockupOrder', () => {
      h.render();
      const ids = ['adhocPanelTitle', 'adhocPanelProperty', 'adhocPanelArea', 'adhocDeadlinePicker', 'adhocPanelUrgent',
        'adhocPanelTag-5', 'adhocPanelDescription', 'adhocPanelPhotoAdd', 'adhocPanelFolder', 'adhocPanelComments', 'adhocPanelHistory'];
      const all = Array.from(h.fixture.nativeElement.querySelectorAll('[id]')).map((e: any) => e.id);
      const positions = ids.map((id) => all.indexOf(id));
      expect(positions.every((p) => p >= 0)).toBe(true);
      expect([...positions].sort((a, b) => a - b)).toEqual(positions);
    });

    it('editingTitle_showsDraftBar_undoRestores', async () => {
      h.render();
      expect(h.q('#adhocDraftBar')).toBeNull();
      h.type('#adhocPanelTitle', 'Skift pære i laden');
      expect(h.component.dirty).toBe(true);
      expect(h.q('#adhocDraftBar')).not.toBeNull();
      h.click('#adhocDraftUndo');
      expect(h.component.draft.title).toBe('Skift pære');
      expect(h.q('#adhocDraftBar')).toBeNull();
    });

    it('propertyChange_clearsArea', () => {
      h.render();
      h.component.onPropertyChange(2);
      expect(h.component.draft.areaId).toBeNull();
      expect(h.state.getAreasForProperty).toHaveBeenLastCalledWith(2);
      expect(h.component.areas.map((a) => a.name)).toEqual(['Lade']);
    });

    it('save_sendsBuildUpdateModel_withEditVersion', () => {
      h.render();
      h.service.updateTask.mockReturnValue(of({success: true, model: panelTestTask({title: 'Nyt', editVersion: 5})}));
      h.type('#adhocPanelTitle', 'Nyt');
      h.click('#adhocDraftSave');
      const [id, body] = h.service.updateTask.mock.lastCall;
      expect(id).toBe(7);
      expect(body).toMatchObject({
        title: 'Nyt', expectedEditVersion: 4, assignedWorkerIds: null, photoIds: null,
        skipAssigneeReconcile: true, skipPhotoReconcile: true, visibleFrom: '2026-12-02T00:00:00Z',
        executionRule: 1, deadlineReminderRepeat: 1, deadlineDate: '2026-12-10',
      });
    });

    it('save_success_emitsChanged_andHidesBar', () => {
      h.render();
      h.service.updateTask.mockReturnValue(of({success: true, model: panelTestTask({title: 'Nyt', editVersion: 5})}));
      h.type('#adhocPanelTitle', 'Nyt');
      h.click('#adhocDraftSave');
      expect(h.events.changed).toBe(1);
      expect(h.q('#adhocDraftBar')).toBeNull();
      expect(h.component.task.editVersion).toBe(5);
      expect(h.toastr.error).not.toHaveBeenCalled();
    });

    it('save_keepsPendingRecipients', () => {
      h.render();
      h.service.updateTask.mockReturnValue(of({success: true, model: panelTestTask({title: 'Nyt'})}));
      h.component.pending = {siteIds: [100, 101], groupIds: []};
      h.type('#adhocPanelTitle', 'Nyt');
      h.click('#adhocDraftSave');
      expect(h.component.pending.siteIds).toEqual([100, 101]);
    });

    it('save_editConflict_keepsTheDraft_oneMessage_thenSavesOnTheNewVersion', () => {
      h.render();
      h.service.updateTask.mockReturnValue(of({success: false, message: 'edit_conflict'}));
      h.task = panelTestTask({title: 'Skiftet af en anden', editVersion: 6});
      h.type('#adhocPanelTitle', 'Mit forslag');
      h.component.pending = {siteIds: [100, 101], groupIds: []};
      h.click('#adhocDraftSave');
      expect(h.toastr.error).toHaveBeenCalledTimes(1);
      expect(h.toastr.error).toHaveBeenCalledWith(
        'Opgaven er ændret af en anden. Dine ændringer er bevaret – gem igen for at gemme oven i den nye version.');
      expect(h.service.getTask).toHaveBeenCalledTimes(2);
      expect(h.component.draft.title).toBe('Mit forslag');
      expect(h.component.pending.siteIds).toEqual([100, 101]);
      expect(h.component.base.title).toBe('Skiftet af en anden');
      expect(h.component.task.editVersion).toBe(6);
      expect(h.component.dirty).toBe(true);
      expect(h.events.changed).toBe(0);

      // Gem again: on the new version, and it goes through.
      h.service.updateTask.mockReturnValue(of({success: true, model: panelTestTask({title: 'Mit forslag', editVersion: 7})}));
      h.click('#adhocDraftSave');
      expect(h.service.updateTask.mock.lastCall[1]).toMatchObject({title: 'Mit forslag', expectedEditVersion: 6});
      expect(h.component.dirty).toBe(false);
      expect(h.events.changed).toBe(1);
    });

    it('save_otherRefusal_showsServerMessageOnce_reloads_keepsTheDraft', () => {
      h.render();
      h.service.updateTask.mockReturnValue(of({success: false, message: 'Nope'}));
      h.type('#adhocPanelTitle', 'Mit forslag');
      h.click('#adhocDraftSave');
      expect(h.toastr.error).toHaveBeenCalledTimes(1);
      expect(h.toastr.error).toHaveBeenCalledWith('Nope');
      expect(h.service.getTask).toHaveBeenCalledTimes(2);
      expect(h.component.draft.title).toBe('Mit forslag');
    });

    it('folderChange_movesAtOnce_withoutGem', () => {
      h.render();
      h.component.onFolderChange(11);
      expect(h.folders.moveTasks).toHaveBeenCalledWith({taskIds: [7], folderId: 11});
      expect(h.service.updateTask).not.toHaveBeenCalled();
      expect(h.component.task.folderId).toBe(11);
      expect(h.events.changed).toBe(1);
      h.component.onFolderChange(0);
      expect(h.folders.moveTasks).toHaveBeenLastCalledWith({taskIds: [7], folderId: null});
    });

    it('folderChange_refused_revertsSelection', () => {
      h.render();
      h.folders.moveTasks.mockReturnValue(of({success: false, message: 'Nope'}));
      h.component.onFolderChange(11);
      expect(h.component.folderValue).toBe(0);
      expect(h.component.task.folderId).toBeNull();
      expect(h.events.changed).toBe(0);
    });

    it('photoAdd_uploadsAtOnce', () => {
      h.render();
      h.service.uploadPhoto.mockReturnValue(of({success: true, model: {id: 51, contentType: 'image/png'}}));
      const file = new File(['x'], 'a.png', {type: 'image/png'});
      h.component.onAddPhotos([file]);
      expect(h.service.uploadPhoto).toHaveBeenCalledWith(7, file);
      expect(h.component.photos.map((p) => p.id)).toEqual([50, 51]);
      expect(h.events.changed).toBe(1);
    });

    it('photoRemove_confirmThenDelete', () => {
      h.render();
      h.service.removePhoto.mockReturnValue(of({success: true, model: panelTestTask({photos: []})}));
      h.dialog.open.mockReturnValueOnce({afterClosed: () => of(false)});
      h.click('#adhocPanelPhotoRemove-50');
      expect(h.service.removePhoto).not.toHaveBeenCalled();
      h.click('#adhocPanelPhotoRemove-50');
      expect(h.service.removePhoto).toHaveBeenCalledWith(7, 50);
      expect(h.component.photos).toEqual([]);
    });

    it('newTag_createsAndSelects', () => {
      h.render();
      h.service.createTag.mockReturnValue(of({success: true, model: {id: 9, name: 'Indkøb', isUserTag: false}}));
      h.component.newTagName = ' Indkøb ';
      h.component.onCreateTag();
      expect(h.service.createTag).toHaveBeenCalledWith('Indkøb');
      expect(h.component.draft.tagIds).toEqual([5, 9]);
      expect(h.state.loadTags).toHaveBeenCalled();
    });

    it('history_rendersEvents_groupsByName', () => {
      h.task = panelTestTask({
        events: [{
          id: 1, type: 4, actorKind: 1, actorSiteId: null, actorUserId: 1, actorName: 'John Smith',
          occurredAt: '2026-12-09T13:05:00Z', channel: 0, addedSiteIds: [100], removedSiteIds: [],
          addedGroupIds: [3], removedGroupIds: [], comment: null, folderPath: null, synthesized: false,
        }],
      });
      h.render();
      const row = h.q('#adhocPanelHistory [data-type="Dispatched"]');
      expect(row.textContent).toBe('Udsendt af dig kl. 14.05 til Jane Doe, Teknik');
    });

    it('taskIdChange_reloads', () => {
      h.render();
      h.task = panelTestTask({id: 8, title: 'Anden'});
      h.fixture.componentRef.setInput('taskId', 8);
      h.detect();
      expect(h.service.getTask).toHaveBeenLastCalledWith(8);
      expect(h.q('#adhocPanel').getAttribute('data-task-id')).toBe('8');
      expect(h.component.draft.title).toBe('Anden');
    });

    it('sendComment_updatesComments_keepsDraft', () => {
      h.render();
      h.service.addComment.mockReturnValue(of({success: true, model: panelTestTask({
        comments: [{authorWorkerId: 0, authorName: 'John Smith', createdAt: '2026-12-09T13:05:00Z', text: 'Hej'}],
        editVersion: 9,
      })}));
      h.type('#adhocPanelTitle', 'Ændret');
      h.component.onSendComment('Hej');
      expect(h.service.addComment).toHaveBeenCalledWith(7, 'Hej');
      expect(h.component.task.comments.length).toBe(1);
      expect(h.component.draft.title).toBe('Ændret');
      expect(h.component.task.editVersion).toBe(4);
    });

    it('close_withDirtyDraft_asksToDiscard', () => {
      h.render();
      h.type('#adhocPanelTitle', 'Ændret');
      h.click('#adhocPanelClose');
      expect(h.events.closed).toBe(0);
      expect(h.q('#adhocPanelBlockedReason').textContent).toContain('Ændringer er ikke gemt');
      h.click('#adhocPanelDiscardCancel');
      expect(h.q('#adhocPanelBlocked')).toBeNull();
      expect(h.component.draft.title).toBe('Ændret');
      h.click('#adhocPanelClose');
      h.click('#adhocPanelDiscardConfirm');
      expect(h.events.closed).toBe(1);
      expect(h.component.dirty).toBe(false);
    });

    it('close_clean_closesAtOnce', () => {
      h.render();
      expect(h.component.requestClose()).toBe(true);
      expect(h.events.closed).toBe(1);
    });

    it('archived_fieldsDisabled', async () => {
      h.task = panelTestTask({status: AdhocTaskStatus.Archived});
      h.render();
      await h.settle();
      expect(h.q<HTMLInputElement>('#adhocPanelTitle').disabled).toBe(true);
      expect(h.q<HTMLTextAreaElement>('#adhocPanelDescription').disabled).toBe(true);
      expect(h.q('#adhocPanelPhotoAdd')).toBeNull();
      expect(h.q('#adhocPanelCommentInput')).toBeNull();
    });
  });

  it('employeeNonCreator_fieldsDisabled', async () => {
    h = new PanelHarness({...OWNER, role: 'employee', siteId: 999, userId: 9});
    h.render();
    await h.settle();
    expect(h.q<HTMLInputElement>('#adhocPanelTitle').disabled).toBe(true);
    expect(h.q('#adhocPanelNewTag')).toBeNull();
    expect(h.q('#adhocPanelPhotoRemove-50')).toBeNull();
    h.component.onSave();
    expect(h.service.updateTask).not.toHaveBeenCalled();
  });
});

describe('AdhocTaskPanelComponent (Tildelt and Udsend)', () => {
  let h: PanelHarness;
  const fordel = () => panelTestTask({status: AdhocTaskStatus.ToDistribute, assignedWorkerIds: [], deadlineDate: null});
  const dispatchOk = (key = 'AdhocToastDispatched') => of({
    success: true,
    model: {task: panelTestTask(), toast: {key, title: 'Skift pære', list: 'Jane Doe', deadline: '10.12.2026'}},
  });

  afterEach(() => h?.destroy());

  it('dispatch_disabledWithoutRecipients', () => {
    h = new PanelHarness(OWNER, fordel()).render();
    expect(h.q<HTMLButtonElement>('#adhocDispatchBtn').disabled).toBe(true);
    h.component.onPendingChange({siteIds: [100], groupIds: []});
    h.detect();
    expect(h.q<HTMLButtonElement>('#adhocDispatchBtn').disabled).toBe(false);
  });

  it('dispatch_labelOnFordel', () => {
    h = new PanelHarness(OWNER, fordel()).render();
    expect(h.component.actions.dispatchLabelKey).toBe('Send out task');
  });

  it('dispatch_labelOtherwise_isAgain', () => {
    h = new PanelHarness().render();
    expect(h.component.actions.dispatchLabelKey).toBe('Send out task again');
  });

  it('dispatch_hintOnFordelMissingDeadline', () => {
    h = new PanelHarness(OWNER, fordel()).render();
    h.component.onPendingChange({siteIds: [100], groupIds: []});
    expect(h.component.dispatchHintKey).toBe('Choose recipients under Assigned to and a deadline under Deadline.');
    h.component.onDeadlineChange({date: '2026-12-11', timeMinutes: null});
    expect(h.component.dispatchHintKey).toBeNull();
    h.detect();
    expect(h.q('#adhocDispatchHint')).toBeNull();
  });

  it('dispatch_sendsPendingSetDeadlineAndTypedComment', () => {
    h = new PanelHarness(OWNER, fordel()).render();
    h.service.dispatchTask.mockReturnValue(dispatchOk());
    h.component.onPendingChange({siteIds: [100], groupIds: [3]});
    h.component.onDeadlineChange({date: '2026-12-11', timeMinutes: null});
    h.detect();
    h.component.commentsRef.text = '  Husk stigen ';
    h.click('#adhocDispatchBtn');
    const [id, body] = h.service.dispatchTask.mock.lastCall;
    expect(id).toBe(7);
    expect(body).toMatchObject({
      siteIds: [100], groupIds: [3], deadlineDate: '2026-12-11', deadlineTimeMinutes: null,
      comment: 'Husk stigen', expectedEditVersion: 4,
    });
    expect(body.clientRequestId).toMatch(/^[0-9a-f-]{36}$/);
  });

  it('dispatch_unchangedDeadline_sendsNull', () => {
    h = new PanelHarness().render();
    h.service.dispatchTask.mockReturnValue(dispatchOk('AdhocToastRedispatched'));
    h.click('#adhocDispatchBtn');
    const body = h.service.dispatchTask.mock.lastCall[1];
    expect(body.deadlineDate).toBeNull();
    expect(body.comment).toBeNull();
    expect(body.siteIds).toEqual([100]);
  });

  it('dispatch_disabledWhenOtherDraftFieldsDirty', () => {
    h = new PanelHarness().render();
    h.type('#adhocPanelTitle', 'Ændret');
    expect(h.q<HTMLButtonElement>('#adhocDispatchBtn').disabled).toBe(true);
    expect(h.component.dispatchHintKey).toBe('Save or undo the changes first.');
    h.component.onDispatch();
    expect(h.service.dispatchTask).not.toHaveBeenCalled();
  });

  it('dispatch_success_showsTranslatedToastFor5s_emitsChangedAndClosed', () => {
    h = new PanelHarness().render();
    h.service.dispatchTask.mockReturnValue(dispatchOk());
    h.click('#adhocDispatchBtn');
    expect(h.toastr.success).toHaveBeenCalledTimes(1);
    expect(h.toastr.success).toHaveBeenCalledWith('"Skift pære" er fordelt til Jane Doe med frist 10.12.2026.', '', {timeOut: 5000});
    expect(h.events.changed).toBe(1);
    expect(h.events.closed).toBe(1);
  });

  it('dispatch_editConflict_showsOneMessage_keepsPending', () => {
    h = new PanelHarness().render();
    h.service.dispatchTask.mockReturnValue(of({success: false, message: 'edit_conflict'}));
    h.component.onPendingChange({siteIds: [100, 101], groupIds: []});
    h.detect();
    h.click('#adhocDispatchBtn');
    expect(h.toastr.error).toHaveBeenCalledTimes(1);
    expect(h.toastr.error).toHaveBeenCalledWith(
      'Opgaven er ændret af en anden. Dine ændringer er bevaret – gem igen for at gemme oven i den nye version.');
    expect(h.toastr.success).not.toHaveBeenCalled();
    expect(h.service.getTask).toHaveBeenCalledTimes(2);
    expect(h.component.pending).toEqual({siteIds: [100, 101], groupIds: []});
    expect(h.events.closed).toBe(0);
  });

  it('dispatch_doubleClick_sendsOnce', () => {
    h = new PanelHarness().render();
    const inFlight = new Subject<any>();
    h.service.dispatchTask.mockReturnValue(inFlight);
    h.component.onDispatch();
    h.component.onDispatch();
    h.detect();
    expect(h.q<HTMLButtonElement>('#adhocDispatchBtn').disabled).toBe(true);
    expect(h.service.dispatchTask).toHaveBeenCalledTimes(1);
  });

  it('cancel_resetsPending', () => {
    h = new PanelHarness().render();
    expect(h.q('#adhocDispatchCancel')).toBeNull();
    h.component.onPendingChange({siteIds: [], groupIds: [3]});
    h.detect();
    h.click('#adhocDispatchCancel');
    expect(h.component.pending).toEqual({siteIds: [100], groupIds: []});
    expect(h.q('#adhocDispatchCancel')).toBeNull();
  });

  it('close_withPendingRecipients_asksToDiscard', () => {
    h = new PanelHarness().render();
    h.component.onPendingChange({siteIds: [100, 101], groupIds: []});
    h.detect();
    expect(h.component.requestClose()).toBe(false);
    h.detect();
    expect(h.q('#adhocPanelBlockedReason').textContent).toBe('Du har ikke udsendt ændringer');
    expect(h.events.closed).toBe(0);
  });

  it('close_afterCancelOrUndo_closes', () => {
    h = new PanelHarness().render();
    h.component.onPendingChange({siteIds: [], groupIds: []});
    h.component.onCancelRecipients();
    h.type('#adhocPanelTitle', 'Ændret');
    h.component.onUndo();
    expect(h.component.requestClose()).toBe(true);
    expect(h.events.closed).toBe(1);
  });

  it('discard_dropsPendingAndCloses', () => {
    h = new PanelHarness().render();
    h.component.onPendingChange({siteIds: [101], groupIds: []});
    h.component.requestClose();
    h.detect();
    h.click('#adhocPanelDiscardConfirm');
    expect(h.component.pending).toEqual({siteIds: [100], groupIds: []});
    expect(h.events.closed).toBe(1);
  });

  it('escape_requestsClose', () => {
    h = new PanelHarness().render();
    h.q('#adhocPanelTitle').dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true}));
    expect(h.events.closed).toBe(1);
  });

  it('escape_withPrompt_keepsEditing', () => {
    h = new PanelHarness().render();
    h.type('#adhocPanelTitle', 'Ændret');
    h.component.requestClose();
    h.detect();
    h.q('#adhocPanelTitle').dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true}));
    expect(h.component.leavePrompt).toBeNull();
    expect(h.events.closed).toBe(0);
  });

  it('archived_hidesDispatchBlock', () => {
    h = new PanelHarness(OWNER, panelTestTask({status: AdhocTaskStatus.Archived})).render();
    expect(h.q('#adhocDispatchBlock')).toBeNull();
  });

  it('employee_hidesDispatchBlock_andAssigneeEditing', () => {
    h = new PanelHarness({...OWNER, role: 'employee', siteId: 300, userId: 9}).render();
    expect(h.q('#adhocDispatchBlock')).toBeNull();
    expect(h.q('#adhocAssigneeAdd')).toBeNull();
  });
});

describe('AdhocTaskPanelComponent (footer)', () => {
  let h: PanelHarness;
  const withStatus = (status: AdhocTaskStatus) => new PanelHarness(OWNER, panelTestTask({status})).render();
  const visible = () => ['#adhocPanelComplete', '#adhocPanelArchive', '#adhocPanelRestore', '#adhocPanelDelete']
    .filter((id) => !!h.q(id));

  afterEach(() => h?.destroy());

  it('footer_visibilityPerStatus fordel', () => {
    h = withStatus(AdhocTaskStatus.ToDistribute);
    expect(visible()).toEqual(['#adhocPanelArchive', '#adhocPanelDelete']);
  });

  it('footer_visibilityPerStatus ny', () => {
    h = withStatus(AdhocTaskStatus.New);
    expect(visible()).toEqual(['#adhocPanelComplete', '#adhocPanelArchive', '#adhocPanelDelete']);
  });

  it('footer_visibilityPerStatus igang', () => {
    h = withStatus(AdhocTaskStatus.InProgress);
    expect(visible()).toEqual(['#adhocPanelComplete', '#adhocPanelArchive', '#adhocPanelDelete']);
  });

  it('footer_visibilityPerStatus udf', () => {
    h = withStatus(AdhocTaskStatus.Done);
    expect(visible()).toEqual(['#adhocPanelArchive', '#adhocPanelDelete']);
  });

  it('footer_visibilityPerStatus ark', () => {
    h = withStatus(AdhocTaskStatus.Archived);
    expect(visible()).toEqual(['#adhocPanelRestore', '#adhocPanelDelete']);
  });

  it('complete_opensPerformerModal_thenReloads', () => {
    h = withStatus(AdhocTaskStatus.New);
    h.click('#adhocPanelComplete');
    expect(h.dialog.open.mock.lastCall[1].data).toEqual({id: 7, propertyId: 1, title: 'Skift pære'});
    expect(h.service.getTask).toHaveBeenCalledTimes(2);
    expect(h.events.changed).toBe(1);
  });

  it('archive_thenReloads', () => {
    h = withStatus(AdhocTaskStatus.Done);
    h.service.archiveTask.mockReturnValue(of({success: true, model: panelTestTask({status: AdhocTaskStatus.Archived})}));
    h.click('#adhocPanelArchive');
    expect(h.service.archiveTask).toHaveBeenCalledWith(7);
    expect(h.events.changed).toBe(1);
    expect(h.q('#adhocPanelRestore')).not.toBeNull();
  });

  it('restore_thenReloads', () => {
    h = withStatus(AdhocTaskStatus.Archived);
    h.service.restoreTask.mockReturnValue(of({success: true, model: panelTestTask({status: AdhocTaskStatus.Done})}));
    h.click('#adhocPanelRestore');
    expect(h.service.restoreTask).toHaveBeenCalledWith(7);
    expect(h.events.changed).toBe(1);
    expect(h.q('#adhocPanelArchive')).not.toBeNull();
  });

  it('delete_showsC8Text_cancelKeepsTask', () => {
    h = withStatus(AdhocTaskStatus.New);
    h.click('#adhocPanelDelete');
    expect(h.q('#adhocPanelDeleteBar').textContent).toContain('Delete the task? It cannot be restored. Comments and pictures are deleted too.');
    h.click('#adhocPanelDeleteCancel');
    expect(h.q('#adhocPanelDeleteBar')).toBeNull();
    expect(h.service.deleteTask).not.toHaveBeenCalled();
  });

  it('delete_confirm_emitsChangedAndClosed', () => {
    h = withStatus(AdhocTaskStatus.New);
    h.service.deleteTask.mockReturnValue(of({success: true}));
    h.click('#adhocPanelDelete');
    h.click('#adhocPanelDeleteConfirm');
    expect(h.service.deleteTask).toHaveBeenCalledWith(7);
    expect(h.events.changed).toBe(1);
    expect(h.events.closed).toBe(1);
  });

  it('copy_emitsOpenTaskWithCopyId', () => {
    h = withStatus(AdhocTaskStatus.New);
    h.dialog.open.mockReturnValue({afterClosed: () => of(panelTestTask({id: 70}))});
    h.component.onCopy();
    expect(h.dialog.open.mock.lastCall[1].data).toEqual({id: 7, title: 'Skift pære'});
    expect(h.events.openTask).toEqual([70]);
    expect(h.events.changed).toBe(1);
  });

  it('footerAction_whilePending_asksFirst', () => {
    h = withStatus(AdhocTaskStatus.New);
    h.component.onPendingChange({siteIds: [101], groupIds: []});
    h.detect();
    h.click('#adhocPanelArchive');
    expect(h.service.archiveTask).not.toHaveBeenCalled();
    expect(h.q('#adhocPanelBlocked')).not.toBeNull();
    h.service.archiveTask.mockReturnValue(of({success: true, model: panelTestTask({status: AdhocTaskStatus.Archived})}));
    h.click('#adhocPanelDiscardConfirm');
    expect(h.service.archiveTask).toHaveBeenCalledWith(7);
  });

  it('employeeNonCreator_noArchiveNoDelete', () => {
    h = new PanelHarness({...OWNER, role: 'employee', siteId: 999, userId: 9}).render();
    expect(visible()).toEqual(['#adhocPanelComplete']);
  });
});

describe('AdhocTaskPanelComponent (create)', () => {
  let h: PanelHarness;

  function create(defaultFolderId: number | null = null): PanelHarness {
    h = new PanelHarness();
    h.state.properties = [{id: 1, name: 'Example Farm A/S'}];
    return h.render({mode: 'create', defaultFolderId});
  }

  function fill(title = 'Skift pære'): void {
    h.type('#adhocPanelTitle', title);
  }

  beforeEach(() => {
    if (!globalThis.URL.createObjectURL) {
      (globalThis.URL as any).createObjectURL = () => 'blob:x';
      (globalThis.URL as any).revokeObjectURL = () => undefined;
    }
  });

  afterEach(() => h?.destroy());

  it('create_noRecipients_postsD1Defaults_toastToDistribute', () => {
    create();
    h.service.createTask.mockReturnValue(of({success: true, model: panelTestTask({id: 80, status: AdhocTaskStatus.ToDistribute})}));
    fill();
    expect(h.q('#adhocPanelCreate').textContent).toContain('Create task');
    expect(h.q('#adhocCreateHint')).not.toBeNull();
    h.click('#adhocPanelCreate');
    const body = h.service.createTask.mock.lastCall[0];
    expect(body).toMatchObject({
      title: 'Skift pære', propertyId: 1, assignedWorkerIds: [], groupIds: [], executionRule: 0,
      deadlineReminder: true, deadlineReminderTimeMinutes: 480, deadlineReminderRepeat: 0, visibleFrom: null,
      visibleReminder: false, folderId: null,
    });
    expect(body.clientRequestId).toMatch(/^[0-9a-f-]{36}$/);
    expect(h.toastr.success).toHaveBeenCalledWith('"Skift pære" ligger i Til fordeling.', '', {timeOut: 5000});
    expect(h.events.changed).toBe(1);
    expect(h.events.closed).toBe(1);
  });

  it('create_withRecipients_buttonLabel_andDispatchToast', () => {
    create();
    h.service.createTask.mockReturnValue(of({success: true, model: panelTestTask({id: 80})}));
    fill();
    h.component.onPendingChange({siteIds: [100], groupIds: [3]});
    h.component.onDeadlineChange({date: '2026-12-10', timeMinutes: null});
    h.detect();
    expect(h.q('#adhocPanelCreate').textContent).toContain('Create and send out');
    expect(h.q('#adhocCreateHint')).toBeNull();
    h.click('#adhocPanelCreate');
    expect(h.service.createTask.mock.lastCall[0]).toMatchObject({assignedWorkerIds: [100], groupIds: [3], deadlineDate: '2026-12-10'});
    expect(h.toastr.success).toHaveBeenCalledWith('"Skift pære" er fordelt til Teknik, Jane Doe med frist 10.12.2026.', '', {timeOut: 5000});
  });

  it('create_usesDefaultFolder_andFolderChange', () => {
    create(11);
    h.service.createTask.mockReturnValue(of({success: true, model: panelTestTask({id: 80})}));
    expect(h.component.folderValue).toBe(11);
    fill();
    h.click('#adhocPanelCreate');
    expect(h.service.createTask.mock.lastCall[0].folderId).toBe(11);
    expect(h.folders.moveTasks).not.toHaveBeenCalled();
  });

  it('create_folderChange_staysInTheDraft', () => {
    create(11);
    h.component.onFolderChange(0);
    expect(h.component.draftFolderId).toBeNull();
    expect(h.folders.moveTasks).not.toHaveBeenCalled();
  });

  it('create_uploadsQueuedPhotosInOrder_thenCloses', () => {
    create();
    h.service.createTask.mockReturnValue(of({success: true, model: panelTestTask({id: 80})}));
    h.service.uploadPhoto.mockReturnValue(of({success: true, model: {id: 1, contentType: 'image/png'}}));
    const a = new File(['a'], 'a.png');
    const b = new File(['b'], 'b.png');
    h.component.onAddPhotos([a, b]);
    h.detect();
    expect(h.q('#adhocPanelQueuedPhoto-1')).not.toBeNull();
    h.dialog.open.mockReturnValueOnce({afterClosed: () => of(false)});
    h.click('#adhocPanelQueuedPhotoRemove-1');
    expect(h.q('#adhocPanelQueuedPhoto-1')).not.toBeNull();
    expect(h.service.uploadPhoto).not.toHaveBeenCalled();
    fill();
    h.click('#adhocPanelCreate');
    expect(h.service.uploadPhoto.mock.calls.map((c: any[]) => [c[0], c[1]])).toEqual([[80, a], [80, b]]);
    expect(h.events.closed).toBe(1);
  });

  it('create_disabledWithoutTitleOrProperty', () => {
    create();
    expect(h.q<HTMLButtonElement>('#adhocPanelCreate').disabled).toBe(true);
    fill();
    expect(h.q<HTMLButtonElement>('#adhocPanelCreate').disabled).toBe(false);
    h.component.onPropertyChange(null);
    h.detect();
    expect(h.q<HTMLButtonElement>('#adhocPanelCreate').disabled).toBe(true);
  });

  it('create_preselectsTheOnlyProperty', () => {
    create();
    expect(h.component.draft.propertyId).toBe(1);
    expect(h.state.getWorkersForProperty).toHaveBeenCalledWith(1);
  });

  it('create_doubleClick_postsOnce', () => {
    create();
    h.service.createTask.mockReturnValue(new Subject<any>());
    fill();
    h.component.onCreate();
    h.component.onCreate();
    expect(h.service.createTask).toHaveBeenCalledTimes(1);
  });

  it('create_refusal_staysOpen', () => {
    create();
    h.service.createTask.mockReturnValue(of({success: false, message: 'Nope'}));
    fill();
    h.click('#adhocPanelCreate');
    expect(h.events.closed).toBe(0);
    expect(h.toastr.success).not.toHaveBeenCalled();
    expect(h.q<HTMLButtonElement>('#adhocPanelCreate').disabled).toBe(false);
  });

  it('create_hidesCommentsHistoryDispatchAndFooter', () => {
    create();
    for (const id of ['#adhocPanelComments', '#adhocPanelHistory', '#adhocDispatchBlock', '#adhocPanelFooter', '#adhocPanelMore', '#adhocDraftBar']) {
      expect(h.q(id)).toBeNull();
    }
    expect(h.q('#adhocPanelHeader').textContent.trim()).toBe('New task');
    expect(h.q('#adhocPanel').getAttribute('data-mode')).toBe('create');
    expect(h.service.getTask).not.toHaveBeenCalled();
  });

  it('create_closeWithTitle_asksToDiscard', () => {
    create();
    expect(h.component.requestClose()).toBe(true);
    expect(h.events.closed).toBe(1);
    fill();
    expect(h.component.requestClose()).toBe(false);
    h.detect();
    expect(h.q('#adhocPanelBlockedReason').textContent).toBe('Ændringer er ikke gemt');
  });
});

describe('AdhocTaskPanelComponent (fix round: late answers, races, guards)', () => {
  let h: PanelHarness;

  afterEach(() => h?.destroy());

  it('archive_answerAfterSwitchingRow_doesNotTouchTheNewTask', () => {
    h = new PanelHarness().render();
    const archive = new Subject<any>();
    h.service.archiveTask.mockReturnValue(archive);
    h.component.onArchive();
    h.task = panelTestTask({id: 8, title: 'Anden'});
    h.fixture.componentRef.setInput('taskId', 8);
    h.detect();
    archive.next({success: true, model: panelTestTask({id: 7, status: AdhocTaskStatus.Archived})});
    archive.complete();
    expect(h.component.task.id).toBe(8);
    expect(h.component.actions.showRestore).toBe(false);
    expect(h.events.changed).toBe(1);
  });

  it('dispatch_answerAfterSwitchingRow_doesNotCloseTheNewTask', () => {
    h = new PanelHarness().render();
    const dispatch = new Subject<any>();
    h.service.dispatchTask.mockReturnValue(dispatch);
    h.component.onDispatch();
    h.task = panelTestTask({id: 8, title: 'Anden'});
    h.fixture.componentRef.setInput('taskId', 8);
    h.detect();
    dispatch.next({success: true, model: {task: panelTestTask(), toast: {key: 'AdhocToastRedispatched', title: 'Skift pære', list: 'Jane Doe', deadline: ''}}});
    expect(h.events.changed).toBe(1);
    expect(h.events.closed).toBe(0);
  });

  it('save_answerAfterSwitchingRow_keepsTheNewTasksDraft', () => {
    h = new PanelHarness().render();
    const save = new Subject<any>();
    h.service.updateTask.mockReturnValue(save);
    h.type('#adhocPanelTitle', 'Nyt');
    h.click('#adhocDraftSave');
    h.task = panelTestTask({id: 8, title: 'Anden'});
    h.fixture.componentRef.setInput('taskId', 8);
    h.detect();
    save.next({success: false, message: 'edit_conflict'});
    expect(h.component.task.id).toBe(8);
    expect(h.service.getTask).toHaveBeenCalledTimes(2);
  });

  it('propertyRace_anOlderPropertysLateAreasDoNotOverwrite', () => {
    h = new PanelHarness().render();
    const slow = new Subject<any>();
    h.state.getAreasForProperty.mockImplementation((id: number) => (id === 1 ? slow : of([{id: 20, propertyId: 2, name: 'Lade'}])));
    h.component.onPropertyChange(1);
    h.component.onPropertyChange(2);
    slow.next([{id: 10, propertyId: 1, name: 'Stald 1'}]);
    expect(h.component.areas.map((a) => a.name)).toEqual(['Lade']);
  });

  it('propertyRace_createMode_workersOfTheOlderPropertyDoNotOverwrite', () => {
    h = new PanelHarness();
    h.state.properties = [{id: 1, name: 'A'}, {id: 2, name: 'B'}];
    h.render({mode: 'create'});
    const slow = new Subject<any>();
    h.state.getWorkersForProperty.mockImplementation((id: number) => (id === 1 ? slow : of([{workerId: 200, displayName: 'John Smith', propertyIds: [2]}])));
    h.component.onPropertyChange(1);
    h.component.onPropertyChange(2);
    slow.next([{workerId: 100, displayName: 'Jane Doe', propertyIds: [1]}]);
    slow.complete();
    expect(h.component.workers.map((w) => w.displayName)).toEqual(['John Smith']);
  });

  it('delete_doubleConfirm_deletesOnce', () => {
    h = new PanelHarness().render();
    h.service.deleteTask.mockReturnValue(new Subject<any>());
    h.component.onDeleteAsk();
    h.component.onDeleteConfirm();
    h.component.onDeleteConfirm();
    expect(h.service.deleteTask).toHaveBeenCalledTimes(1);
  });

  it('create_photoUploadFails_keepsThePanelOnTheCreatedTask_withAnError', () => {
    if (!globalThis.URL.createObjectURL) {
      (globalThis.URL as any).createObjectURL = () => 'blob:x';
      (globalThis.URL as any).revokeObjectURL = () => undefined;
    }
    h = new PanelHarness();
    h.state.properties = [{id: 1, name: 'Example Farm A/S'}];
    h.render({mode: 'create'});
    h.service.createTask.mockReturnValue(of({success: true, model: panelTestTask({id: 80, status: AdhocTaskStatus.ToDistribute})}));
    h.service.uploadPhoto.mockReturnValue(of({success: false, message: 'too big'}));
    h.component.onAddPhotos([new File(['a'], 'a.png')]);
    h.type('#adhocPanelTitle', 'Skift pære');
    h.click('#adhocPanelCreate');
    expect(h.component.creating).toBe(false);
    expect(h.toastr.error).toHaveBeenCalledWith('The task was created, but a picture could not be uploaded.');
    expect(h.events.openTask).toEqual([80]);
    expect(h.events.closed).toBe(0);
    expect(h.events.changed).toBe(1);
    expect(h.component.hasUnsavedWork).toBe(false);
  });

  it('removeDeadline_thenDispatch_sendsClearDeadline', () => {
    h = new PanelHarness().render();
    h.service.dispatchTask.mockReturnValue(of({success: true, model: {task: panelTestTask(), toast: {key: 'AdhocToastRedispatched', title: '', list: '', deadline: ''}}}));
    h.component.onDeadlineChange({date: null, timeMinutes: null});
    h.detect();
    h.click('#adhocDispatchBtn');
    expect(h.service.dispatchTask.mock.lastCall[1]).toMatchObject({deadlineDate: null, deadlineTimeMinutes: null, clearDeadline: true});
  });

  it('unchangedDeadline_thenDispatch_doesNotClear', () => {
    h = new PanelHarness().render();
    h.service.dispatchTask.mockReturnValue(new Subject<any>());
    h.click('#adhocDispatchBtn');
    expect(h.service.dispatchTask.mock.lastCall[1]).toMatchObject({deadlineDate: null, clearDeadline: false});
  });

  it('typedComment_countsAsUnsavedWork_andDiscardClearsIt', () => {
    h = new PanelHarness().render();
    h.component.commentsRef.text = 'Husk stigen';
    expect(h.component.requestClose()).toBe(false);
    h.detect();
    expect(h.component.leavePrompt.messageKey).toBe('Your comment is not sent');
    h.click('#adhocPanelDiscardConfirm');
    expect(h.component.commentsRef.text).toBe('');
    expect(h.events.closed).toBe(1);
  });

  it('requestLeave_stay_runsOnCancel', () => {
    h = new PanelHarness().render();
    h.type('#adhocPanelTitle', 'Ændret');
    const calls: string[] = [];
    h.component.requestLeave(() => calls.push('go'), () => calls.push('stay'));
    h.detect();
    h.click('#adhocPanelDiscardCancel');
    expect(calls).toEqual(['stay']);
  });

  it('destroy_withAWaitingLeave_answersStay', () => {
    h = new PanelHarness().render();
    h.type('#adhocPanelTitle', 'Ændret');
    const calls: string[] = [];
    h.component.requestLeave(() => calls.push('go'), () => calls.push('stay'));
    h.fixture.destroy();
    expect(calls).toEqual(['stay']);
  });

  it('reloadReplacingTheDraft_withAWaitingLeave_answersStay', () => {
    h = new PanelHarness().render();
    h.type('#adhocPanelTitle', 'Ændret');
    const calls: string[] = [];
    h.component.requestLeave(() => calls.push('go'), () => calls.push('stay'));
    h.service.archiveTask.mockReturnValue(of({success: true, model: panelTestTask({status: AdhocTaskStatus.Archived})}));
    (h.component as any).applyTask(panelTestTask({title: 'Fra serveren'}));
    expect(calls).toEqual(['stay']);
    expect(h.component.leavePrompt).toBeNull();
  });

  it('beforeunload_onlyWithUnsavedWork', () => {
    h = new PanelHarness().render();
    const clean = new Event('beforeunload', {cancelable: true});
    window.dispatchEvent(clean);
    expect(clean.defaultPrevented).toBe(false);
    h.type('#adhocPanelTitle', 'Ændret');
    const dirty = new Event('beforeunload', {cancelable: true});
    window.dispatchEvent(dirty);
    expect(dirty.defaultPrevented).toBe(true);
  });
});

describe('AdhocTaskPanelComponent (Historik after writes)', () => {
  let h: PanelHarness;
  const ev = (id: number, type: number) => ({
    id, type, actorKind: 1, actorSiteId: null, actorUserId: 1, actorName: 'John Smith',
    occurredAt: '2026-12-09T13:05:00Z', channel: 0, addedSiteIds: [], removedSiteIds: [],
    addedGroupIds: [], removedGroupIds: [], comment: null, folderPath: null, synthesized: false,
  });
  const historyTypes = () => Array.from(h.fixture.nativeElement.querySelectorAll('#adhocPanelHistory [data-type]'))
    .map((e: any) => e.getAttribute('data-type'));

  afterEach(() => h?.destroy());

  it('open_justCreatedTask_rendersTheCreatedRow', () => {
    h = new PanelHarness(OWNER, panelTestTask({status: AdhocTaskStatus.ToDistribute, events: [ev(1, 1)]})).render();
    expect(historyTypes()).toEqual(['Created']);
  });

  it('save_refetchesTheTask_andRendersTheEditedRow_keepingPending', () => {
    h = new PanelHarness(OWNER, panelTestTask({events: [ev(1, 1)]})).render();
    // The PUT answer has no events (write responses carry none); the GET after it has them.
    h.service.updateTask.mockReturnValue(of({success: true, model: panelTestTask({title: 'Nyt', editVersion: 5, events: []})}));
    h.task = panelTestTask({title: 'Nyt', editVersion: 5, events: [ev(1, 1), ev(2, 3)]});
    h.component.pending = {siteIds: [100, 101], groupIds: []};
    h.type('#adhocPanelTitle', 'Nyt');
    h.click('#adhocDraftSave');
    expect(h.service.getTask).toHaveBeenCalledTimes(2);
    expect(historyTypes()).toEqual(['Created', 'Edited']);
    expect(h.component.pending.siteIds).toEqual([100, 101]);
    expect(h.component.task.editVersion).toBe(5);
  });

  it('comment_refetchesTheHistory_keepsTheDraft', () => {
    h = new PanelHarness(OWNER, panelTestTask({events: [ev(1, 1)]})).render();
    h.service.addComment.mockReturnValue(of({success: true, model: panelTestTask({events: [], comments: []})}));
    h.task = panelTestTask({events: [ev(1, 1), ev(3, 4)]});
    h.type('#adhocPanelTitle', 'Ændret');
    h.component.onSendComment('Hej');
    h.detect();
    expect(historyTypes()).toEqual(['Created', 'Dispatched']);
    expect(h.component.draft.title).toBe('Ændret');
  });

  it('archive_refetchesTheHistory', () => {
    h = new PanelHarness(OWNER, panelTestTask({status: AdhocTaskStatus.Done, events: [ev(1, 1)]})).render();
    h.service.archiveTask.mockReturnValue(of({success: true, model: panelTestTask({status: AdhocTaskStatus.Archived, events: []})}));
    h.task = panelTestTask({status: AdhocTaskStatus.Archived, events: [ev(1, 1), ev(4, 10)]});
    h.click('#adhocPanelArchive');
    expect(historyTypes()).toEqual(['Created', 'Archived']);
  });

  it('save_keepsTheShownRows_untilTheRefetchResolves', () => {
    h = new PanelHarness(OWNER, panelTestTask({events: [ev(1, 1)]})).render();
    const refetch = new Subject<any>();
    h.service.updateTask.mockReturnValue(of({success: true, model: panelTestTask({title: 'Nyt', editVersion: 5, events: []})}));
    h.service.getTask.mockReturnValueOnce(refetch);
    h.type('#adhocPanelTitle', 'Nyt');
    h.click('#adhocDraftSave');
    expect(historyTypes()).toEqual(['Created']);
    refetch.next({success: true, model: panelTestTask({title: 'Nyt', editVersion: 5, events: [ev(1, 1), ev(2, 3)]})});
    h.detect();
    expect(historyTypes()).toEqual(['Created', 'Edited']);
  });

  it('archive_keepsTheShownRows_untilTheRefetchResolves', () => {
    h = new PanelHarness(OWNER, panelTestTask({status: AdhocTaskStatus.Done, events: [ev(1, 1)]})).render();
    h.service.archiveTask.mockReturnValue(of({success: true, model: panelTestTask({status: AdhocTaskStatus.Archived, events: []})}));
    h.service.getTask.mockReturnValueOnce(new Subject<any>());
    h.click('#adhocPanelArchive');
    expect(historyTypes()).toEqual(['Created']);
    expect(h.q('#adhocPanelRestore')).not.toBeNull();
  });

  it('refresh_afterSwitchingTask_isDropped', () => {
    h = new PanelHarness(OWNER, panelTestTask({events: [ev(1, 1)]})).render();
    const slowGet = new Subject<any>();
    h.service.updateTask.mockReturnValue(of({success: true, model: panelTestTask({title: 'Nyt', events: []})}));
    h.service.getTask.mockReturnValueOnce(slowGet);
    h.type('#adhocPanelTitle', 'Nyt');
    h.click('#adhocDraftSave');
    h.task = panelTestTask({id: 8, title: 'Anden', events: []});
    h.fixture.componentRef.setInput('taskId', 8);
    h.detect();
    slowGet.next({success: true, model: panelTestTask({events: [ev(1, 1), ev(2, 3)]})});
    expect(h.component.task.id).toBe(8);
    expect(historyTypes()).toEqual([]);
  });
});

describe('AdhocTaskPanelComponent (live refresh)', () => {
  let h: PanelHarness;
  const ev = (id: number, type: number) => ({
    id, type, actorKind: 1, actorSiteId: null, actorUserId: 1, actorName: 'John Smith',
    occurredAt: '2026-12-09T13:05:00Z', channel: 0, addedSiteIds: [], removedSiteIds: [],
    addedGroupIds: [], removedGroupIds: [], comment: null, folderPath: null, synthesized: false,
  });

  afterEach(() => h?.destroy());

  it('live_change_without_unsaved_work_takes_the_server_task', () => {
    h = new PanelHarness(OWNER, panelTestTask()).render();
    h.service.getTaskQuiet.mockReturnValue(of({success: true, model: panelTestTask({title: 'B'})}));
    h.component.refreshFromLive(false);
    expect(h.service.getTaskQuiet).toHaveBeenCalledWith(7);
    expect(h.component.task.title).toBe('B');
    expect(h.component.draft.title).toBe('B');
    expect(h.toastr.error).not.toHaveBeenCalled();
    expect(h.toastr.success).not.toHaveBeenCalled();
  });

  it('live_change_with_unsaved_work_keeps_draft_and_version', () => {
    h = new PanelHarness(OWNER, panelTestTask({events: [ev(1, 1)]})).render();
    h.type('#adhocPanelTitle', 'Mine');
    h.service.getTaskQuiet.mockReturnValue(of({
      success: true, model: panelTestTask({title: 'Theirs', editVersion: 9, events: [ev(1, 1), ev(2, 3)]}),
    }));
    h.component.refreshFromLive(false);
    h.detect();
    expect(h.component.draft.title).toBe('Mine');
    expect(h.component.task.editVersion).toBe(4);
    expect(h.component.historyRows.length).toBe(2);
  });

  it('live_removed_and_gone_closes_the_panel', () => {
    h = new PanelHarness(OWNER, panelTestTask()).render();
    h.service.getTaskQuiet.mockReturnValue(of({success: false}));
    h.component.refreshFromLive(true);
    expect(h.events.closed).toBe(1);
  });

  it('live_removed_but_still_readable_stays_open', () => {
    h = new PanelHarness(OWNER, panelTestTask()).render();
    h.service.getTaskQuiet.mockReturnValue(of({success: true, model: panelTestTask({propertyId: 9})}));
    h.component.refreshFromLive(true);
    expect(h.events.closed).toBe(0);
    expect(h.component.task.propertyId).toBe(9);
  });

  it('live_removed_with_unsaved_work_stays_open', () => {
    h = new PanelHarness(OWNER, panelTestTask()).render();
    h.type('#adhocPanelTitle', 'Mine');
    h.service.getTaskQuiet.mockReturnValue(of({success: false}));
    h.component.refreshFromLive(true);
    expect(h.events.closed).toBe(0);
    expect(h.component.draft.title).toBe('Mine');
  });

  it('live_changed_with_success_false_does_not_close', () => {
    h = new PanelHarness(OWNER, panelTestTask()).render();
    h.service.getTaskQuiet.mockReturnValue(of({success: false}));
    h.component.refreshFromLive(false);
    expect(h.events.closed).toBe(0);
    expect(h.component.task.title).toBe('Skift pære');
  });

  it('network_error_never_closes', () => {
    h = new PanelHarness(OWNER, panelTestTask()).render();
    h.service.getTaskQuiet.mockReturnValue(throwError(() => new HttpErrorResponse({status: 0})));
    h.component.refreshFromLive(true);
    expect(h.events.closed).toBe(0);
    expect(h.component.task.title).toBe('Skift pære');
    expect(h.toastr.error).not.toHaveBeenCalled();
  });

  it('skipped_while_saving', () => {
    h = new PanelHarness(OWNER, panelTestTask()).render();
    h.component.saving = true;
    h.component.refreshFromLive(false);
    expect(h.service.getTaskQuiet).not.toHaveBeenCalled();
  });

  it('create_mode_ignores_live_refresh', () => {
    h = new PanelHarness(OWNER).render({mode: 'create'});
    h.component.refreshFromLive(true);
    expect(h.service.getTaskQuiet).not.toHaveBeenCalled();
    expect(h.events.closed).toBe(0);
  });

  it('a_newer_live_get_cancels_the_older_one', () => {
    h = new PanelHarness(OWNER, panelTestTask()).render();
    const first = new Subject<any>();
    h.service.getTaskQuiet.mockReturnValueOnce(first);
    h.component.refreshFromLive(false);
    h.service.getTaskQuiet.mockReturnValueOnce(of({success: true, model: panelTestTask({title: 'Newer'})}));
    h.component.refreshFromLive(false);
    first.next({success: true, model: panelTestTask({title: 'Older'})});
    expect(h.component.task.title).toBe('Newer');
  });

  it('live_answer_after_switching_task_is_dropped', () => {
    h = new PanelHarness(OWNER, panelTestTask()).render();
    const slow = new Subject<any>();
    h.service.getTaskQuiet.mockReturnValueOnce(slow);
    h.component.refreshFromLive(true);
    h.task = panelTestTask({id: 8, title: 'Anden'});
    h.fixture.componentRef.setInput('taskId', 8);
    h.detect();
    slow.next({success: false});
    expect(h.events.closed).toBe(0);
    expect(h.component.task.id).toBe(8);
  });
});
