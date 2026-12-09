import {describe, it, expect, beforeEach, beforeAll, afterAll, vi} from 'vitest';
// The real component graph reaches host eform-cases -> ng-gallery, which throws
// "Cannot access 'GalleryItemComponent' before initialization" under the Angular
// test builder; the gallery is not under test, so stub the package.
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));
import {FormBuilder} from '@angular/forms';
import {of, throwError} from 'rxjs';
import {AdhocTaskDrawerComponent, AdhocTaskDrawerData} from './adhoc-task-drawer.component';
import {AdhocTaskModel} from '../../../../models';

/**
 * Spy-service unit test for `AdhocTaskDrawerComponent` (M5/F7). Authored,
 * not run - jest runs from the host frontend only (repo convention).
 */
describe('AdhocTaskDrawerComponent', () => {
  let dialogRefSpy: any;
  let adhocStateServiceSpy: any;
  let adhocServiceSpy: any;
  let gallerySpy: any;
  let lightboxSpy: any;
  let matDialogSpy: any;
  let overlaySpy: any;
  let toastrSpy: any;
  let translateSpy: any;

  const existingTask: AdhocTaskModel = {
    id: 42,
    createdByWorkerId: 100,
    createdAt: '2026-04-01T00:00:00Z',
    title: 'Fix roof',
    description: 'Leak near the chimney',
    urgent: true,
    propertyId: 1,
    areaId: 10,
    tagIds: [1000],
    photos: [{id: 5000, contentType: 'image/png'}],
    visibleFrom: null,
    deadline: '2026-04-20T00:00:00Z',
    visibleReminder: false,
    deadlineReminder: true,
    deadlineReminderRepeat: 1,
    visibleReminderTimeMinutes: 480,
    deadlineReminderTimeMinutes: 540,
    executionRule: 0,
    assignedWorkerIds: [100],
    assignmentLog: [],
    completed: false,
    completedByWorkerId: null,
    completedAt: null,
    archived: false,
    archivedAt: null,
    comments: [],
  };

  function buildComponent(data: AdhocTaskDrawerData): AdhocTaskDrawerComponent {
    dialogRefSpy = {close: vi.fn()};
    adhocStateServiceSpy = {
      properties: [{id: 1, name: 'Gård Nord'}],
      tags: [{id: 1000, name: 'Vedligehold', isUserTag: false}],
      getAreasForProperty: vi.fn().mockReturnValue(of([{id: 10, propertyId: 1, name: 'Stald 1'}])),
      getWorkersForProperty: vi.fn().mockReturnValue(of([{workerId: 100, displayName: 'Mette Hansen', propertyIds: [1]}])),
      loadTags: vi.fn().mockReturnValue(of([])),
      getMe: vi.fn().mockReturnValue(of({
        actorKind: 1, siteId: null, userId: 1, name: 'Owner', role: 'owner', propertyIds: [1], timeZone: 'Europe/Copenhagen',
      })),
    };
    adhocServiceSpy = {
      createTask: vi.fn(),
      updateTask: vi.fn(),
      createTag: vi.fn(),
      uploadPhoto: vi.fn(),
      addComment: vi.fn(),
      getPhotoBlob: vi.fn(),
      removePhoto: vi.fn(),
      getTask: vi.fn(),
    };
    toastrSpy = {error: vi.fn()};
    translateSpy = {instant: vi.fn((key: string) => key)};
    gallerySpy = {ref: vi.fn().mockReturnValue({load: vi.fn()})};
    lightboxSpy = {open: vi.fn()};
    matDialogSpy = {open: vi.fn()};
    // dialogConfigHelper(overlay) only touches scrollStrategies.reposition().
    overlaySpy = {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}};

    const component = new AdhocTaskDrawerComponent(
      dialogRefSpy,
      data,
      new FormBuilder(),
      adhocStateServiceSpy,
      adhocServiceSpy,
      gallerySpy,
      lightboxSpy,
      matDialogSpy,
      overlaySpy,
      toastrSpy,
      translateSpy,
    );
    component.ngOnInit();
    return component;
  }

  /** An edit-mode drawer on `existingTask`, with `overrides` applied to the task. */
  function buildEditComponent(overrides: Partial<AdhocTaskModel> = {}): AdhocTaskDrawerComponent {
    return buildComponent({mode: 'edit', task: {...existingTask, ...overrides}});
  }

  describe('create mode', () => {
    let component: AdhocTaskDrawerComponent;

    beforeEach(() => {
      component = buildComponent({mode: 'create'});
    });

    it('defaults to an empty/blank form, executionRule 0, no tags/assignees', () => {
      expect(component.form.get('title').value).toBe('');
      expect(component.form.get('urgent').value).toBe(false);
      expect(component.executionRule).toBe(0);
      expect(component.tagIds).toEqual([]);
      expect(component.assignedWorkerIds).toEqual([]);
    });

    it('onSave calls createTask with the built model and closes on success', () => {
      adhocServiceSpy.createTask.mockReturnValue(of({success: true, model: {id: 99, photos: []}}));
      component.form.patchValue({title: 'New task', propertyId: 1});
      component.onSave();

      expect(adhocServiceSpy.createTask).toHaveBeenCalled();
      const sentModel = adhocServiceSpy.createTask.mock.lastCall[0];
      expect(sentModel.title).toBe('New task');
      expect(sentModel.propertyId).toBe(1);
      expect(sentModel.executionRule).toBe(0);
      expect(sentModel.deadlineReminderTimeMinutes).toBe(480); // default 08:00
      expect(dialogRefSpy.close).toHaveBeenCalledWith(true);
    });

    it('does not call createTask when the form is invalid (missing required title/propertyId)', () => {
      component.onSave();
      expect(adhocServiceSpy.createTask).not.toHaveBeenCalled();
    });

    // #1086: the tag picker must stay available while creating, even though
    // a fresh task has no tags yet.
    it('showTagsSection is true in create mode despite tagIds being empty', () => {
      expect(component.tagIds).toEqual([]);
      expect(component.showTagsSection).toBe(true);
    });

    // #1100: queued (create-mode) previews get the same confirm gate as
    // existing photos.
    it('onDeleteQueuedPhoto removes the queued file only after the modal confirms', () => {
      (URL as any).revokeObjectURL = vi.fn();
      component.queuedPhotoFiles = [new File([''], 'a.png', {type: 'image/png'})];
      component.queuedPhotoPreviews = ['blob:a'];
      matDialogSpy.open.mockReturnValue({afterClosed: () => of(true)});
      component.onDeleteQueuedPhoto(0);
      expect(component.queuedPhotoFiles).toEqual([]);
      expect(component.queuedPhotoPreviews).toEqual([]);
      expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:a');
    });

    it('onDeleteQueuedPhoto keeps the queued file when the modal is cancelled', () => {
      (URL as any).revokeObjectURL = vi.fn();
      component.queuedPhotoFiles = [new File([''], 'a.png', {type: 'image/png'})];
      component.queuedPhotoPreviews = ['blob:a'];
      matDialogSpy.open.mockReturnValue({afterClosed: () => of(false)});
      component.onDeleteQueuedPhoto(0);
      expect(component.queuedPhotoFiles.length).toBe(1);
      expect(component.queuedPhotoPreviews).toEqual(['blob:a']);
      expect(URL.revokeObjectURL).not.toHaveBeenCalled();
    });
  });

  describe('view mode', () => {
    it('disables the form and exposes the existing task/tags/assignees read-only', () => {
      const component = buildComponent({mode: 'view', task: existingTask});
      expect(component.form.disabled).toBe(true);
      expect(component.readonly).toBe(true);
      expect(component.tagIds).toEqual([1000]);
      expect(component.assignedWorkerIds).toEqual([100]);
      expect(component.visiblePhotos).toEqual([{id: 5000, contentType: 'image/png'}]);
    });

    // #1086: the "Etiketter" heading and the (empty) chip container must not
    // render at all when a read-only task has no tags - no heading, no grey box.
    it('showTagsSection is false when the task has no tags', () => {
      const component = buildComponent({mode: 'view', task: {...existingTask, tagIds: []}});
      expect(component.showTagsSection).toBe(false);
    });

    it('showTagsSection is true when the task has tags', () => {
      const component = buildComponent({mode: 'view', task: existingTask});
      expect(component.showTagsSection).toBe(true);
    });
  });

  describe('created by (M6)', () => {
    it('shows createdByName when set', () => {
      const component = buildComponent({mode: 'view', task: {...existingTask, createdByName: 'Jane Doe'}});
      expect(component.createdByLabel(component.task)).toBe('Jane Doe');
    });

    it('falls back to the worker name when createdByName is empty', () => {
      const component = buildComponent({mode: 'view', task: {...existingTask, createdByName: ''}});
      expect(component.createdByLabel(component.task)).toBe('Mette Hansen');
    });
  });

  describe('edit mode', () => {
    let component: AdhocTaskDrawerComponent;

    beforeEach(() => {
      component = buildEditComponent();
    });

    it('populates the form from the existing task', () => {
      expect(component.form.get('title').value).toBe('Fix roof');
      expect(component.form.get('urgent').value).toBe(true);
      expect(component.form.get('deadlineReminderTime').value).toBe('09:00');
    });

    it('onToggleTag removes a selected tag and re-adds it', () => {
      component.onToggleTag(1000);
      expect(component.tagIds).toEqual([]);
      component.onToggleTag(1000);
      expect(component.tagIds).toEqual([1000]);
    });

    // #1086: in edit mode the picker stays visible even after the last tag
    // is removed, so the user can still add tags back.
    it('showTagsSection stays true in edit mode after removing the last tag', () => {
      component.onToggleTag(1000);
      expect(component.tagIds).toEqual([]);
      expect(component.showTagsSection).toBe(true);
    });

    // #1088: executionRule and assignedWorkerIds are independent fields -
    // toggling "Everyone"/"Assigned only" must never mutate the assignees,
    // otherwise a single toggle click during an edit session silently
    // deletes named assignees server-side on save.
    it('onExecutionRuleChange(1) ("Everyone") preserves a non-empty assignedWorkerIds', () => {
      expect(component.assignedWorkerIds).toEqual([100]);
      component.onExecutionRuleChange(1);
      expect(component.executionRule).toBe(1);
      expect(component.assignedWorkerIds).toEqual([100]);
    });

    it('onExecutionRuleChange back to 0 ("Assigned only") also preserves assignedWorkerIds', () => {
      component.onExecutionRuleChange(1);
      component.onExecutionRuleChange(0);
      expect(component.executionRule).toBe(0);
      expect(component.assignedWorkerIds).toEqual([100]);
    });

    it('onSave after toggling to "Everyone" sends executionRule 1 AND the original assignedWorkerIds', () => {
      adhocServiceSpy.updateTask.mockReturnValue(of({success: true}));
      component.onExecutionRuleChange(1);
      component.onSave();

      const sentModel = adhocServiceSpy.updateTask.mock.lastCall[1];
      expect(sentModel.executionRule).toBe(1);
      expect(sentModel.assignedWorkerIds).toEqual([100]);
    });

    // #1100: the delete-X never removes a photo directly - the "Slet
    // billede?" confirm modal gates both the existing- and queued-photo
    // flavours, and only a confirmed close performs the removal.
    it('onDeleteExistingPhoto removes the photo only after the modal confirms', () => {
      matDialogSpy.open.mockReturnValue({afterClosed: () => of(true)});
      component.onDeleteExistingPhoto({id: 5000, contentType: 'image/png'});
      expect(matDialogSpy.open).toHaveBeenCalled();
      expect(component.visiblePhotos).toEqual([]);
    });

    it('onDeleteExistingPhoto keeps the photo when the modal is cancelled', () => {
      matDialogSpy.open.mockReturnValue({afterClosed: () => of(false)});
      component.onDeleteExistingPhoto({id: 5000, contentType: 'image/png'});
      expect(matDialogSpy.open).toHaveBeenCalled();
      expect(component.visiblePhotos).toEqual([{id: 5000, contentType: 'image/png'}]);
    });

    // Design-spec Surface 2: ESC/scrim-click must cancel (the module-default
    // dialogConfigHelper sets disableClose: true, which this flow overrides)
    // and the dialog is announced as an alertdialog.
    it('opens the photo-delete confirm as a cancellable alertdialog', () => {
      matDialogSpy.open.mockReturnValue({afterClosed: () => of(false)});
      component.onDeleteExistingPhoto({id: 5000, contentType: 'image/png'});
      const config = matDialogSpy.open.mock.lastCall[1];
      expect(config.disableClose).toBe(false);
      expect(config.role).toBe('alertdialog');
    });

    it('removeExistingPhoto hides the photo, and the PUT leaves photos alone (photoIds null)', () => {
      adhocServiceSpy.updateTask.mockReturnValue(of({success: true}));
      adhocServiceSpy.removePhoto.mockReturnValue(of({success: true}));
      component.removeExistingPhoto({id: 5000, contentType: 'image/png'});
      expect(component.visiblePhotos).toEqual([]);

      component.onSave();
      const sentModel = adhocServiceSpy.updateTask.mock.lastCall[1];
      expect(sentModel.photoIds).toBeNull();
    });

    // WS-G (decision G7): staged deletes go through DELETE {id}/photos/{photoId}, after the PUT (an edit_conflict
    // then leaves nothing half-applied; removals never bump editVersion).
    it('save removes staged photos with removePhoto after the PUT', () => {
      const order: string[] = [];
      adhocServiceSpy.removePhoto.mockImplementation((taskId: number, photoId: number) => {
        order.push(`remove ${taskId}/${photoId}`);
        return of({success: true});
      });
      adhocServiceSpy.updateTask.mockImplementation(() => {
        order.push('put');
        return of({success: true});
      });
      component.removeExistingPhoto({id: 5000, contentType: 'image/png'});

      component.onSave();

      expect(order).toEqual(['put', 'remove 42/5000']);
      expect(dialogRefSpy.close).toHaveBeenCalledWith(true);
    });

    it('a refused photo removal stops the save, keeps the drawer open and reloads the task', () => {
      const twoPhotos = buildEditComponent({photos: [{id: 5000, contentType: 'image/png'}, {id: 5001, contentType: 'image/png'}]});
      adhocServiceSpy.updateTask.mockReturnValue(of({success: true}));
      adhocServiceSpy.removePhoto.mockReturnValue(of({success: false, message: 'refused'}));
      adhocServiceSpy.getTask.mockReturnValue(of({success: true, model: {...existingTask, editVersion: 2}}));
      twoPhotos.removeExistingPhoto({id: 5000, contentType: 'image/png'});
      twoPhotos.removeExistingPhoto({id: 5001, contentType: 'image/png'});

      twoPhotos.onSave();

      expect(adhocServiceSpy.removePhoto).toHaveBeenCalledTimes(1);
      expect(dialogRefSpy.close).not.toHaveBeenCalled();
      expect(adhocServiceSpy.getTask).toHaveBeenCalledWith(42);
      expect(twoPhotos.task.editVersion).toBe(2);
      expect(twoPhotos.removedPhotoIds.size).toBe(0);
      expect(twoPhotos.saving).toBe(false);
    });

    it('an HTTP error resets saving', () => {
      adhocServiceSpy.updateTask.mockReturnValue(throwError(() => new Error('offline')));

      component.onSave();

      expect(component.saving).toBe(false);
      expect(dialogRefSpy.close).not.toHaveBeenCalled();
    });

    it('save without staged deletes calls no removePhoto', () => {
      adhocServiceSpy.updateTask.mockReturnValue(of({success: true}));
      component.onSave();
      expect(adhocServiceSpy.removePhoto).not.toHaveBeenCalled();
    });

    it('save sends expectedEditVersion', () => {
      const versioned = buildEditComponent({editVersion: 7});
      adhocServiceSpy.updateTask.mockReturnValue(of({success: true}));
      versioned.onSave();
      expect(adhocServiceSpy.updateTask.mock.lastCall[1].expectedEditVersion).toBe(7);
    });

    it('edit_conflict shows the conflict toast and reloads', () => {
      adhocServiceSpy.updateTask.mockReturnValue(of({success: false, message: 'edit_conflict'}));
      adhocServiceSpy.getTask.mockReturnValue(of({success: true, model: {...existingTask, title: 'Changed', editVersion: 8}}));
      component.removeExistingPhoto({id: 5000, contentType: 'image/png'});

      component.onSave();

      expect(adhocServiceSpy.removePhoto).not.toHaveBeenCalled();
      expect(toastrSpy.error).toHaveBeenCalledTimes(1);
      expect(toastrSpy.error).toHaveBeenCalledWith('Task was changed by someone else');
      expect(adhocServiceSpy.getTask).toHaveBeenCalledWith(42);
      expect(component.task.editVersion).toBe(8);
      expect(component.form.get('title').value).toBe('Changed');
      expect(dialogRefSpy.close).not.toHaveBeenCalled();
      expect(component.saving).toBe(false);
    });

    it('onSave calls updateTask(taskId, model) and closes on success', () => {
      adhocServiceSpy.updateTask.mockReturnValue(of({success: true}));
      component.onSave();
      expect(adhocServiceSpy.updateTask).toHaveBeenCalled();
      expect(adhocServiceSpy.updateTask.mock.lastCall[0]).toBe(42);
      expect(dialogRefSpy.close).toHaveBeenCalledWith(true);
    });

    it('canComplete is true for an open task, and onCompleteTask closes with the {action, task} signal', () => {
      expect(component.canComplete).toBe(true);
      component.onCompleteTask();
      expect(dialogRefSpy.close).toHaveBeenCalledWith({action: 'complete', task: existingTask});
    });

    it('canComplete is false once the task is completed or archived', () => {
      const completed = buildEditComponent({completed: true});
      expect(completed.canComplete).toBe(false);
      const archived = buildEditComponent({archived: true});
      expect(archived.canComplete).toBe(false);
    });

    it('onAddComment posts the trimmed text and replaces the local task with the response', () => {
      const updated = {...existingTask, comments: [{authorWorkerId: 100, createdAt: '2026-04-02T00:00:00Z', text: 'Looks fixed'}]};
      adhocServiceSpy.addComment.mockReturnValue(of({success: true, model: updated}));
      component.newCommentText = '  Looks fixed  ';
      component.onAddComment();
      expect(adhocServiceSpy.addComment).toHaveBeenCalledWith(42, 'Looks fixed');
      expect(component.task).toEqual(updated);
      expect(component.newCommentText).toBe('');
    });
  });

  // #1565: safety net for the Adhoc rebuild. These pin how the drawer maps
  // dates and reminder times onto the wire TODAY (PARSING_DATE_FORMAT =
  // yyyy-MM-dd'T'HH:mm:ss.SSS'Z'): the browser's local wall-clock time is
  // sent with a literal "Z", it is not converted to UTC. A rebuild that
  // changes this must change these tests on purpose.
  //
  // The time zone is pinned to Europe/Copenhagen (UTC+2 in April) so the
  // expectations are fixed strings that differ from a real UTC conversion;
  // on a UTC runner the two would be indistinguishable. Node re-reads
  // process.env.TZ on assignment, and the first test fails loudly if the
  // pin did not take effect.
  describe('date and reminder-time mapping (pinned, #1565)', () => {
    const proc = (globalThis as any).process;
    let originalTz: string | undefined;

    beforeAll(() => {
      originalTz = proc.env.TZ;
      proc.env.TZ = 'Europe/Copenhagen';
    });

    afterAll(() => {
      if (originalTz === undefined) {
        delete proc.env.TZ;
      } else {
        proc.env.TZ = originalTz;
      }
    });

    it('runs in Europe/Copenhagen (UTC+2 on 2026-04-20)', () => {
      expect(new Date(2026, 3, 20).getTimezoneOffset()).toBe(-120);
    });

    it('sends a picked date as its local midnight with a literal Z, not as UTC', () => {
      const component = buildComponent({mode: 'create'});
      adhocServiceSpy.createTask.mockReturnValue(of({success: true, model: {id: 99, photos: []}}));
      component.form.patchValue({
        title: 'Dated task',
        propertyId: 1,
        // What mat-datepicker emits: a local-midnight Date.
        deadline: new Date(2026, 3, 20),
        visibleFrom: new Date(2026, 3, 18),
      });
      component.onSave();

      const sentModel = adhocServiceSpy.createTask.mock.lastCall[0];
      // A real UTC conversion would give '2026-04-19T22:00:00.000Z'.
      expect(sentModel.deadline).toBe('2026-04-20T00:00:00.000Z');
      expect(sentModel.visibleFrom).toBe('2026-04-18T00:00:00.000Z');
    });

    it('sends null for empty deadline and visibleFrom', () => {
      const component = buildComponent({mode: 'create'});
      adhocServiceSpy.createTask.mockReturnValue(of({success: true, model: {id: 99, photos: []}}));
      component.form.patchValue({title: 'Undated task', propertyId: 1});
      component.onSave();

      const sentModel = adhocServiceSpy.createTask.mock.lastCall[0];
      expect(sentModel.deadline).toBeNull();
      expect(sentModel.visibleFrom).toBeNull();
    });

    it('re-sends an untouched server deadline shifted by the browser UTC offset', () => {
      // The server's '2026-04-20T00:00:00Z' is parsed as a real UTC instant on
      // load (02:00 in Copenhagen) but formatted back without conversion, so
      // an unchanged deadline drifts two hours on every save.
      const component = buildEditComponent();
      adhocServiceSpy.updateTask.mockReturnValue(of({success: true}));
      component.onSave();

      const sentModel = adhocServiceSpy.updateTask.mock.lastCall[1];
      expect(sentModel.deadline).toBe('2026-04-20T02:00:00.000Z');
      expect(sentModel.visibleFrom).toBeNull();
    });

    it('maps reminder times HH:mm <-> minutes after midnight both ways', () => {
      const component = buildEditComponent({visibleReminderTimeMinutes: 0, deadlineReminderTimeMinutes: 1439});
      expect(component.form.get('visibleReminderTime').value).toBe('00:00');
      expect(component.form.get('deadlineReminderTime').value).toBe('23:59');

      adhocServiceSpy.updateTask.mockReturnValue(of({success: true}));
      component.form.patchValue({visibleReminderTime: '07:05', deadlineReminderTime: '16:30'});
      component.onSave();

      const sentModel = adhocServiceSpy.updateTask.mock.lastCall[1];
      expect(sentModel.visibleReminderTimeMinutes).toBe(7 * 60 + 5);
      expect(sentModel.deadlineReminderTimeMinutes).toBe(16 * 60 + 30);
    });

    it('falls back to 08:00 (480) when a reminder time is cleared', () => {
      const component = buildEditComponent();
      adhocServiceSpy.updateTask.mockReturnValue(of({success: true}));
      component.form.patchValue({deadlineReminderTime: ''});
      component.onSave();

      expect(adhocServiceSpy.updateTask.mock.lastCall[1].deadlineReminderTimeMinutes).toBe(480);
    });
  });

  describe('Historik', () => {
    const historyEvent = (id: number, type: number) => ({
      id, type, actorKind: 1, actorSiteId: null, actorUserId: 2, actorName: 'Jane Doe',
      occurredAt: '2027-01-15T13:05:00Z', channel: 0, addedSiteIds: [], removedSiteIds: [], addedGroupIds: [],
      removedGroupIds: [], comment: null, folderPath: null, synthesized: false,
    });

    it('shows the Historik rows from events, without photo events', () => {
      const component = buildComponent({
        mode: 'view',
        task: {...existingTask, events: [historyEvent(1, 1), historyEvent(2, 15), historyEvent(3, 3)]},
      });

      expect(component.hasHistory).toBe(true);
      expect(component.historyRows.map((r) => r.type)).toEqual(['Created', 'Edited']);
      expect(component.historyRows[1].text).toBe('AdhocEventEdited');
      expect(adhocStateServiceSpy.getMe).toHaveBeenCalledTimes(1);
    });

    it('keeps the legacy assignment log for a task without events', () => {
      const component = buildComponent({mode: 'view', task: existingTask});

      expect(component.hasHistory).toBe(false);
      expect(component.historyRows).toEqual([]);
      expect(adhocStateServiceSpy.getMe).not.toHaveBeenCalled();
    });
  });
});
