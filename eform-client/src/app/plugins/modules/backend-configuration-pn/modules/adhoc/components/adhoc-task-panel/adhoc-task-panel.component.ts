import {
  Component,
  ElementRef,
  EventEmitter,
  HostListener,
  Input,
  OnChanges,
  OnDestroy,
  OnInit,
  Output,
  SimpleChanges,
  ViewChild,
} from '@angular/core';
import {AsyncPipe, NgFor, NgIf} from '@angular/common';
import {FormsModule} from '@angular/forms';
import {MatDialog} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {MatIcon} from '@angular/material/icon';
import {MatIconButton} from '@angular/material/button';
import {MatCheckbox} from '@angular/material/checkbox';
import {MatMenu, MatMenuItem, MatMenuTrigger} from '@angular/material/menu';
import {MtxSelect, MtxSelectOptionTemplate} from '@ng-matero/extensions/select';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {ToastrService} from 'ngx-toastr';
import {Gallery, GalleryItem, ImageItem} from 'ng-gallery';
import {Lightbox} from 'ng-gallery/lightbox';
import {Observable, Subscription, forkJoin, from, of} from 'rxjs';
import {concatMap, toArray} from 'rxjs/operators';
import {dialogConfigHelper} from 'src/app/common/helpers';
import {AuthImagePipe} from 'src/app/common/pipes';
import {
  AdhocAreaModel,
  AdhocFolderModel,
  AdhocGroupModel,
  AdhocMeModel,
  AdhocTaskModel,
  AdhocTaskPhotoModel,
  AdhocTaskStatus,
  AdhocWorkerModel,
} from '../../../../models';
import {BackendConfigurationPnAdhocFoldersService, BackendConfigurationPnAdhocService} from '../../../../services';
import {adhocFolderOptions} from '../../../../components/adhoc-folder-tree/adhoc-folder-tree.util';
import {adhocEffectiveStatus, adhocEventText, adhocEventTypeName, isVisibleAdhocEvent} from '../../adhoc-display.util';
import {AdhocStateService} from '../store';
import {AdhocPhotoDeleteModalComponent} from '../adhoc-photo-delete-modal/adhoc-photo-delete-modal.component';
import {AdhocCompleteModalComponent} from '../adhoc-complete-modal/adhoc-complete-modal.component';
import {AdhocCopyModalComponent} from '../adhoc-copy-modal/adhoc-copy-modal.component';
import {AdhocPanelCommentsComponent} from '../adhoc-panel-comments/adhoc-panel-comments.component';
import {AdhocDeadlinePickerComponent} from '../adhoc-deadline-picker/adhoc-deadline-picker.component';
import {AdhocAssigneeBoxComponent} from '../adhoc-assignee-box/adhoc-assignee-box.component';
import {
  AdhocDeadlineValue,
  AdhocPanelActions,
  AdhocPanelDraft,
  AdhocRecipients,
  buildCreateModel,
  buildUpdateModel,
  draftFromTask,
  formatTenantStamp,
  formatToastDeadline,
  hasRecipients,
  isDraftDirty,
  isLeaderish,
  isOnlyDeadlineDirty,
  newClientRequestId,
  panelActions,
  recipientDiff,
  recipientsOf,
} from './adhoc-task-panel.util';

export type AdhocPanelMode = 'create' | 'edit';

/** The REST message of an `AdhocPreconditionException("edit_conflict")`. */
const EDIT_CONFLICT = 'edit_conflict';

/** "Uden mappe" in the Mappe select (ng-select cannot hold null as a value). */
const NO_FOLDER = 0;

const NO_ACTIONS: AdhocPanelActions = {
  canEdit: false,
  canDispatch: false,
  dispatchLabelKey: 'Send out task',
  showComplete: false,
  showArchive: false,
  showRestore: false,
  canDelete: false,
  canComment: false,
  canMoveFolder: false,
  canCreateTag: false,
};

/** A leave (close, another row, a footer action) waiting for "Kassér" (controller ruling O4). */
interface AdhocLeavePrompt {
  messageKey: string;
  proceed: () => void;
}

/**
 * The M6 side panel (spec §18 Web 2-4): a 380 px `aside` beside the list, not a dialog. Fields are a draft
 * (Fortryd / Gem with expectedEditVersion); Mappe, photos and comments apply at once; recipients stay pending until
 * Udsend. State is component state (O2): only the panel reads it and a draft must not outlive it.
 */
@Component({
  selector: 'app-adhoc-task-panel',
  imports: [
    NgIf,
    NgFor,
    AsyncPipe,
    FormsModule,
    TranslatePipe,
    MatIcon,
    MatIconButton,
    MatCheckbox,
    MatMenu,
    MatMenuItem,
    MatMenuTrigger,
    MtxSelect,
    MtxSelectOptionTemplate,
    AuthImagePipe,
    AdhocPanelCommentsComponent,
    AdhocDeadlinePickerComponent,
    AdhocAssigneeBoxComponent,
  ],
  templateUrl: './adhoc-task-panel.component.html',
})
export class AdhocTaskPanelComponent implements OnInit, OnChanges, OnDestroy {
  @Input() mode: AdhocPanelMode = 'edit';
  /** A change reloads the task (GET {id}). */
  @Input() taskId: number | null = null;
  @Input() folders: AdhocFolderModel[] = [];
  @Input() defaultFolderId: number | null = null;
  @Output() closed = new EventEmitter<void>();
  /** The list and the tree should reload. */
  @Output() changed = new EventEmitter<void>();
  @Output() openTask = new EventEmitter<number>();

  @ViewChild(AdhocPanelCommentsComponent) commentsRef?: AdhocPanelCommentsComponent;
  @ViewChild('panelRoot', {static: true}) panelRoot: ElementRef<HTMLElement>;
  @ViewChild('leavePrompt') leavePromptRef?: ElementRef<HTMLElement>;

  task: AdhocTaskModel | null = null;
  me: AdhocMeModel | null = null;
  base: AdhocPanelDraft = draftFromTask(null);
  draft: AdhocPanelDraft = draftFromTask(null);
  actions: AdhocPanelActions = NO_ACTIONS;
  /** The saved recipients and the pending ones (Tildelt). */
  current: AdhocRecipients = {siteIds: [], groupIds: []};
  pending: AdhocRecipients = {siteIds: [], groupIds: []};
  saving = false;
  creating = false;
  dispatching = false;
  commentSending = false;
  /** The Mappe select's value: a folder id or NO_FOLDER. */
  folderValue = NO_FOLDER;
  folderItems: {id: number; label: string; depth: number}[] = [];
  areas: AdhocAreaModel[] = [];
  workers: AdhocWorkerModel[] = [];
  groups: AdhocGroupModel[] = [];
  historyRows: {type: string; text: string}[] = [];
  newTagName = '';
  /** Create mode: the folder the new task goes to, and the photos uploaded once it exists. */
  draftFolderId: number | null = null;
  queuedPhotos: {file: File; url: string}[] = [];
  /** The inline "Slet opgaven?" bar (C8). */
  deleteConfirm = false;
  leavePrompt: AdhocLeavePrompt | null = null;

  private loadSub$?: Subscription;
  private refSubs: Subscription[] = [];
  private opSub$?: Subscription;

  constructor(
    public adhocStateService: AdhocStateService,
    private adhocService: BackendConfigurationPnAdhocService,
    private foldersService: BackendConfigurationPnAdhocFoldersService,
    private translateService: TranslateService,
    private toastrService: ToastrService,
    private dialog: MatDialog,
    private overlay: Overlay,
    private gallery: Gallery,
    private lightbox: Lightbox,
  ) {}

  get isCreate(): boolean {
    return this.mode === 'create';
  }

  get dirty(): boolean {
    return isDraftDirty(this.base, this.draft);
  }

  get recipientsChanged(): boolean {
    return recipientDiff(this.current, this.pending).changed;
  }

  /** A draft change other than the deadline: Udsend waits for Gem or Fortryd (O4/O5, one request per action). */
  get otherFieldsDirty(): boolean {
    return this.dirty && !isOnlyDeadlineDirty(this.base, this.draft);
  }

  get canSendDispatch(): boolean {
    return hasRecipients(this.pending) && !this.dispatching && !this.otherFieldsDirty;
  }

  get isToDistribute(): boolean {
    return !!this.task && adhocEffectiveStatus(this.task) === AdhocTaskStatus.ToDistribute;
  }

  /** The Udsend block's hint: unsaved fields first, else the advisory one on fordel (Q8). */
  get dispatchHintKey(): string | null {
    if (this.otherFieldsDirty) {
      return 'Save or undo the changes first.';
    }
    if (this.isToDistribute && (!hasRecipients(this.pending) || !this.draft.deadline.date)) {
      return 'Choose recipients under Assigned to and a deadline under Deadline.';
    }
    return null;
  }

  get timeZone(): string | undefined {
    return this.me?.timeZone;
  }

  /** Fields are read-only on an archived task and for a viewer who may not edit it. */
  get fieldsDisabled(): boolean {
    return !this.isCreate && !this.actions.canEdit;
  }

  get headerText(): string {
    if (!this.task) {
      return '';
    }
    return this.translateService.instant('AdhocEventCreated', {
      name: this.task.createdByName ?? '',
      at: formatTenantStamp(this.task.createdAt, this.timeZone),
    });
  }

  get tagOptions(): {id: number; name: string}[] {
    const tags = this.adhocStateService.tags ?? [];
    const unknown = this.draft.tagIds.filter((id) => !tags.some((t) => t.id === id)).map((id) => ({id, name: `${id}`}));
    return [...tags, ...unknown];
  }

  get photos(): AdhocTaskPhotoModel[] {
    return this.task?.photos ?? [];
  }

  get canCreate(): boolean {
    return !this.creating && !!this.draft.title.trim() && this.draft.propertyId != null;
  }

  ngOnInit(): void {
    if (!this.adhocStateService.properties?.length) {
      this.refSubs.push(this.adhocStateService.loadProperties().subscribe(() => this.preselectProperty()));
    }
    if (!this.adhocStateService.tags?.length) {
      this.refSubs.push(this.adhocStateService.loadTags().subscribe());
    }
    this.refSubs.push(this.adhocStateService.getMe().subscribe((me) => {
      this.me = me;
      this.refreshDerived();
    }));
  }

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['folders']) {
      this.rebuildFolderItems();
    }
    if (changes['taskId'] || changes['mode']) {
      this.open();
    }
  }

  ngOnDestroy(): void {
    this.clearQueuedPhotos();
    this.loadSub$?.unsubscribe();
    this.opSub$?.unsubscribe();
    this.refSubs.forEach((s) => s.unsubscribe());
  }

  /** Focus moves into the panel when it opens or switches task. */
  focus(): void {
    this.panelRoot?.nativeElement?.focus();
  }

  private open(): void {
    this.leavePrompt = null;
    this.deleteConfirm = false;
    this.newTagName = '';
    if (this.isCreate) {
      this.startCreate();
    } else if (this.taskId != null) {
      this.reload(this.taskId);
    }
    queueMicrotask(() => this.focus());
  }

  private reload(taskId: number): void {
    this.loadSub$?.unsubscribe();
    this.loadSub$ = this.adhocService.getTask(taskId).subscribe((res) => {
      if (res && res.success && res.model) {
        this.applyTask(res.model);
      }
    });
  }

  /** A task from the server replaces the draft and the pending recipients (load, reload after a refusal). */
  private applyTask(task: AdhocTaskModel): void {
    this.task = task;
    this.base = draftFromTask(task);
    this.draft = draftFromTask(task);
    this.current = recipientsOf(task);
    this.pending = recipientsOf(task);
    this.folderValue = task.folderId ?? NO_FOLDER;
    this.leavePrompt = null;
    this.loadAreas(task.propertyId);
    this.loadRecipientsData(task.propertyId);
    this.refreshDerived();
  }

  /**
   * A server answer to an immediate action (comment, photo, move): the draft and pending recipients stay. The
   * edit version stays the one the draft started from, so a Gem after someone else's edit still gets edit_conflict.
   */
  private absorb(task: AdhocTaskModel): void {
    this.task = {...task, editVersion: this.task?.editVersion ?? task.editVersion};
    this.refreshDerived();
  }

  /** An empty create draft: the folder selected in the tree, the only property when there is just one. */
  private startCreate(): void {
    this.task = null;
    this.base = draftFromTask(null);
    this.draft = draftFromTask(null);
    this.current = {siteIds: [], groupIds: []};
    this.pending = {siteIds: [], groupIds: []};
    this.draftFolderId = this.defaultFolderId ?? null;
    this.folderValue = this.draftFolderId ?? NO_FOLDER;
    this.clearQueuedPhotos();
    this.areas = [];
    this.workers = [];
    this.groups = [];
    this.preselectProperty();
    this.refreshDerived();
  }

  private preselectProperty(): void {
    const properties = this.adhocStateService.properties ?? [];
    if (this.isCreate && this.draft.propertyId == null && properties.length === 1) {
      this.onPropertyChange(properties[0].id);
      this.base = {...this.base, propertyId: properties[0].id};
    }
  }

  private refreshDerived(): void {
    if (this.isCreate) {
      const leader = isLeaderish(this.me);
      this.actions = {...NO_ACTIONS, canCreateTag: leader, canMoveFolder: leader};
      this.historyRows = [];
      return;
    }
    this.actions = this.task ? panelActions(this.task, this.me) : NO_ACTIONS;
    this.rebuildHistory();
  }

  private rebuildHistory(): void {
    const events = (this.task?.events ?? []).filter(isVisibleAdhocEvent);
    this.historyRows = events.map((event) => ({
      type: adhocEventTypeName(event),
      text: adhocEventText(event, this.me, this.translateService,
        (id) => this.workers.find((w) => w.workerId === id)?.displayName ?? `${id}`,
        (id) => this.groups.find((g) => g.id === id)?.name ?? `#${id}`),
    }));
  }

  private rebuildFolderItems(): void {
    this.folderItems = [
      {id: NO_FOLDER, label: this.translateService.instant('No folder'), depth: 0},
      ...adhocFolderOptions(this.folders ?? []),
    ];
  }

  private loadAreas(propertyId: number | null): void {
    if (propertyId == null) {
      this.areas = [];
      return;
    }
    this.refSubs.push(this.adhocStateService.getAreasForProperty(propertyId).subscribe((areas) => (this.areas = areas)));
  }

  /** Workers and groups of the property the recipients belong to (Tildelt, Historik names). */
  private loadRecipientsData(propertyId: number | null): void {
    if (propertyId == null) {
      this.workers = [];
      this.groups = [];
      this.rebuildHistory();
      return;
    }
    this.refSubs.push(forkJoin([
      this.adhocStateService.getWorkersForProperty(propertyId),
      this.adhocStateService.getGroupsForProperty(propertyId),
    ]).subscribe(([workers, groups]) => {
      this.workers = workers;
      this.groups = groups;
      this.rebuildHistory();
    }));
  }

  // -----------------------------------------------------------------
  // Draft
  // -----------------------------------------------------------------

  /** Changing Ejendom clears Område (O3). */
  onPropertyChange(propertyId: number | null): void {
    this.draft = {...this.draft, propertyId, areaId: null};
    this.loadAreas(propertyId);
    if (this.isCreate) {
      // Recipients belong to a property: a new one starts empty.
      this.pending = {siteIds: [], groupIds: []};
      this.loadRecipientsData(propertyId);
    }
  }

  onDeadlineChange(deadline: AdhocDeadlineValue): void {
    this.draft = {...this.draft, deadline};
  }

  isTagSelected(tagId: number): boolean {
    return this.draft.tagIds.includes(tagId);
  }

  onToggleTag(tagId: number): void {
    if (this.fieldsDisabled) {
      return;
    }
    const tagIds = this.draft.tagIds.includes(tagId)
      ? this.draft.tagIds.filter((id) => id !== tagId)
      : [...this.draft.tagIds, tagId];
    this.draft = {...this.draft, tagIds};
  }

  /** "Ny etiket" + "Tilføj": a global tag (leaders only, Q15), selected in the draft. */
  onCreateTag(): void {
    const name = this.newTagName.trim();
    if (!name) {
      return;
    }
    this.opSub$ = this.adhocService.createTag(name).subscribe((res) => {
      if (res && res.success && res.model) {
        this.newTagName = '';
        this.draft = {...this.draft, tagIds: [...this.draft.tagIds, res.model.id]};
        this.refSubs.push(this.adhocStateService.loadTags().subscribe());
      }
    });
  }

  onUndo(): void {
    this.draft = {...this.base, tagIds: [...this.base.tagIds], deadline: {...this.base.deadline}};
    this.loadAreas(this.draft.propertyId);
  }

  /** Gem: PUT with the version the draft started from; one message for a refusal, then the panel reloads. */
  onSave(): void {
    if (this.saving || !this.task || !this.actions.canEdit || !this.dirty) {
      return;
    }
    const task = this.task;
    this.saving = true;
    this.opSub$ = this.adhocService.updateTask(task.id, buildUpdateModel(task, this.draft)).subscribe({
      next: (res) => {
        this.saving = false;
        if (res && res.success && res.model) {
          const pending = this.pending;
          this.applyTask(res.model);
          // Gem never sends recipients: pending changes wait for Udsend (W24).
          this.pending = pending;
          this.changed.emit();
          return;
        }
        this.onRefused(res?.message, task.id);
      },
      error: () => (this.saving = false),
    });
  }

  /** edit_conflict or another refusal: exactly one message, then what the server holds now. */
  private onRefused(message: string | undefined, taskId: number): void {
    if (message === EDIT_CONFLICT) {
      this.toastrService.error(this.translateService.instant('Task was changed by someone else'));
    } else if (message) {
      this.toastrService.error(message);
    }
    this.reload(taskId);
  }

  // -----------------------------------------------------------------
  // Tildelt and Udsend (W23-W26, spec §13.1)
  // -----------------------------------------------------------------

  onPendingChange(pending: AdhocRecipients): void {
    this.pending = pending;
  }

  onCancelRecipients(): void {
    this.pending = recipientsOf(this.task);
  }

  /**
   * Udsend: the pending recipients, the draft's deadline when it changed (else null = keep), the comment being typed
   * and the version the edit started from. One request per click; the green toast carries the server's text.
   */
  onDispatch(): void {
    if (!this.task || !this.actions.canDispatch || !this.canSendDispatch) {
      return;
    }
    const task = this.task;
    const deadlineChanged = isOnlyDeadlineDirty(this.base, this.draft);
    const comment = this.commentsRef?.text?.trim() || null;
    this.dispatching = true;
    this.opSub$ = this.adhocService.dispatchTask(task.id, {
      siteIds: [...this.pending.siteIds],
      groupIds: [...this.pending.groupIds],
      deadlineDate: deadlineChanged ? this.draft.deadline.date : null,
      deadlineTimeMinutes: deadlineChanged && this.draft.deadline.date ? this.draft.deadline.timeMinutes : null,
      comment,
      expectedEditVersion: task.editVersion ?? 0,
      clientRequestId: newClientRequestId(),
    }).subscribe({
      next: (res) => {
        this.dispatching = false;
        if (res && res.success && res.model) {
          const toast = res.model.toast;
          if (toast?.key) {
            this.toastrService.success(this.translateService.instant(toast.key, toast), '', {timeOut: 5000});
          }
          this.changed.emit();
          // Nothing is pending any more: close without asking.
          this.closed.emit();
          return;
        }
        this.onRefused(res?.message, task.id);
      },
      error: () => (this.dispatching = false),
    });
  }

  // -----------------------------------------------------------------
  // Mappe (applies at once, no Gem)
  // -----------------------------------------------------------------

  onFolderChange(value: number | null): void {
    const folderId = value == null || value === NO_FOLDER ? null : value;
    if (this.isCreate) {
      this.draftFolderId = folderId;
      this.folderValue = folderId ?? NO_FOLDER;
      return;
    }
    if (!this.task) {
      return;
    }
    const previous = this.task.folderId ?? null;
    this.folderValue = folderId ?? NO_FOLDER;
    if (folderId === previous) {
      return;
    }
    const taskId = this.task.id;
    this.opSub$ = this.foldersService.moveTasks({taskIds: [taskId], folderId}).subscribe({
      next: (res) => {
        if (res && res.success && this.task?.id === taskId) {
          this.task = {...this.task, folderId};
          this.changed.emit();
        } else {
          this.folderValue = previous ?? NO_FOLDER;
        }
      },
      error: () => (this.folderValue = previous ?? NO_FOLDER),
    });
  }

  // -----------------------------------------------------------------
  // Photos (explicit add/remove, §10.3)
  // -----------------------------------------------------------------

  onFilesSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    const files = Array.from(input.files ?? []);
    input.value = '';
    if (this.isCreate) {
      this.queuedPhotos = [...this.queuedPhotos, ...files.map((file) => ({file, url: URL.createObjectURL(file)}))];
      return;
    }
    if (!files.length || !this.task) {
      return;
    }
    const taskId = this.task.id;
    for (const file of files) {
      this.refSubs.push(this.adhocService.uploadPhoto(taskId, file).subscribe((res) => {
        if (res && res.success && res.model && this.task?.id === taskId) {
          this.task = {...this.task, photos: [...this.task.photos, res.model]};
          this.changed.emit();
        }
      }));
    }
  }

  /** "Slet billede?" first (#1100), then DELETE {id}/photos/{photoId} at once (§10.3). */
  onRemovePhoto(photo: AdhocTaskPhotoModel): void {
    if (!this.task) {
      return;
    }
    const taskId = this.task.id;
    this.confirmPhotoDelete(() => {
      this.opSub$ = this.adhocService.removePhoto(taskId, photo.id).subscribe((res) => {
        if (res && res.success && res.model && this.task?.id === taskId) {
          this.task = {...this.task, photos: res.model.photos};
          this.changed.emit();
        }
      });
    });
  }

  /** A queued (create-mode) photo goes after the same confirm. */
  onRemoveQueuedPhoto(index: number): void {
    this.confirmPhotoDelete(() => this.removeQueuedPhoto(index));
  }

  private confirmPhotoDelete(remove: () => void): void {
    this.opSub$ = this.dialog
      .open(AdhocPhotoDeleteModalComponent, {...dialogConfigHelper(this.overlay), disableClose: false, role: 'alertdialog'})
      .afterClosed()
      .subscribe((confirmed) => confirmed && remove());
  }

  removeQueuedPhoto(index: number): void {
    URL.revokeObjectURL(this.queuedPhotos[index].url);
    this.queuedPhotos = this.queuedPhotos.filter((_, i) => i !== index);
  }

  private clearQueuedPhotos(): void {
    this.queuedPhotos.forEach((p) => URL.revokeObjectURL(p.url));
    this.queuedPhotos = [];
  }

  photoUrl(photo: AdhocTaskPhotoModel): string {
    return this.adhocService.photoUrl(photo.id);
  }

  onViewPhotos(start: AdhocTaskPhotoModel): void {
    const photos = this.photos;
    this.opSub$ = forkJoin(photos.map((p) => this.adhocService.getPhotoBlob(p.id))).subscribe((blobs) => {
      const items: GalleryItem[] = blobs.map((blob) => {
        const url = URL.createObjectURL(blob);
        return new ImageItem({src: url, thumb: url});
      });
      this.gallery.ref('lightbox', {counter: items.length > 1, counterPosition: 'bottom'}).load(items);
      this.lightbox.open(Math.max(0, photos.findIndex((p) => p.id === start.id)));
    });
  }

  // -----------------------------------------------------------------
  // Comments (apply at once)
  // -----------------------------------------------------------------

  onSendComment(text: string): void {
    if (!this.task || this.commentSending) {
      return;
    }
    const taskId = this.task.id;
    this.commentSending = true;
    this.opSub$ = this.adhocService.addComment(taskId, text).subscribe({
      next: (res) => {
        this.commentSending = false;
        if (res && res.success && res.model && this.task?.id === taskId) {
          this.absorb(res.model);
        }
      },
      error: () => (this.commentSending = false),
    });
  }

  // -----------------------------------------------------------------
  // Create mode (Web 3)
  // -----------------------------------------------------------------

  /**
   * One POST with the recipients (the server makes it fordel, or ny + Dispatched), then the queued photos in order,
   * then the toast composed from the J9 keys. A refusal keeps the panel open (its message came from ApiBaseService).
   */
  onCreate(): void {
    if (!this.canCreate) {
      return;
    }
    const draft = this.draft;
    const recipients = this.pending;
    this.creating = true;
    this.opSub$ = this.adhocService
      .createTask(buildCreateModel(draft, recipients, this.draftFolderId, newClientRequestId()))
      .subscribe({
        next: (res) => {
          if (!(res && res.success && res.model)) {
            this.creating = false;
            return;
          }
          const created = res.model;
          this.uploadQueuedPhotos(created.id).subscribe(() => {
            this.creating = false;
            this.showCreatedToast(created, draft, recipients);
            this.clearQueuedPhotos();
            this.changed.emit();
            this.closed.emit();
          });
        },
        error: () => (this.creating = false),
      });
  }

  private uploadQueuedPhotos(taskId: number): Observable<unknown> {
    if (!this.queuedPhotos.length) {
      return of([]);
    }
    return from(this.queuedPhotos.map((p) => p.file)).pipe(
      concatMap((file) => this.adhocService.uploadPhoto(taskId, file)),
      toArray()
    );
  }

  private showCreatedToast(created: AdhocTaskModel, draft: AdhocPanelDraft, recipients: AdhocRecipients): void {
    const title = draft.title.trim();
    let text: string | null = null;
    if (hasRecipients(recipients)) {
      const list = [
        ...recipients.groupIds.map((id) => this.groups.find((g) => g.id === id)?.name ?? `${id}`),
        ...recipients.siteIds.map((id) => this.workers.find((w) => w.workerId === id)?.displayName ?? `${id}`),
      ].join(', ');
      const deadline = formatToastDeadline(draft.deadline);
      const key = deadline ? 'AdhocToastDispatched' : 'AdhocToastDispatchedNoDeadline';
      text = this.translateService.instant(key, {title, list, deadline});
    } else if (adhocEffectiveStatus(created) === AdhocTaskStatus.ToDistribute) {
      text = this.translateService.instant('"{{title}}" is in To distribute.', {title});
    }
    if (text) {
      this.toastrService.success(text, '', {timeOut: 5000});
    }
  }

  // -----------------------------------------------------------------
  // Footer and the "…" menu; each asks first when something is unsaved
  // -----------------------------------------------------------------

  /** Markér udført: the performer modal (empty = the leader is credited, D-13), then what the server holds now. */
  onComplete(): void {
    this.requestLeave(() => {
      const task = this.task;
      if (!task) {
        return;
      }
      this.opSub$ = this.dialog
        .open(AdhocCompleteModalComponent, dialogConfigHelper(this.overlay, {id: task.id, propertyId: task.propertyId, title: task.title}))
        .afterClosed()
        .subscribe((done) => {
          if (done) {
            this.reload(task.id);
            this.changed.emit();
          }
        });
    });
  }

  onArchive(): void {
    this.requestLeave(() => this.task && this.applyLifecycle(this.adhocService.archiveTask(this.task.id)));
  }

  onRestore(): void {
    this.requestLeave(() => this.task && this.applyLifecycle(this.adhocService.restoreTask(this.task.id)));
  }

  private applyLifecycle(request: ReturnType<BackendConfigurationPnAdhocService['archiveTask']>): void {
    this.opSub$ = request.subscribe((res) => {
      if (res && res.success && res.model) {
        this.applyTask(res.model);
        this.changed.emit();
      }
    });
  }

  onDeleteAsk(): void {
    this.requestLeave(() => (this.deleteConfirm = true));
  }

  onDeleteCancel(): void {
    this.deleteConfirm = false;
  }

  onDeleteConfirm(): void {
    if (!this.task) {
      return;
    }
    this.opSub$ = this.adhocService.deleteTask(this.task.id).subscribe((res) => {
      if (res && res.success) {
        this.deleteConfirm = false;
        this.changed.emit();
        this.closed.emit();
      }
    });
  }

  /** "…" > Kopiér opgave: the copy modal, then the panel opens on the copy. */
  onCopy(): void {
    this.requestLeave(() => {
      const task = this.task;
      if (!task) {
        return;
      }
      this.opSub$ = this.dialog
        .open(AdhocCopyModalComponent, dialogConfigHelper(this.overlay, {id: task.id, title: task.title}))
        .afterClosed()
        .subscribe((copy: AdhocTaskModel | false) => {
          if (copy) {
            this.changed.emit();
            this.openTask.emit(copy.id);
          }
        });
    });
  }

  // -----------------------------------------------------------------
  // Leaving the panel (controller ruling O4: confirm "Kassér ændringer?", not a hard block)
  // -----------------------------------------------------------------

  /** Why leaving would lose work, or null when nothing is unsaved. */
  get unsavedMessageKey(): string | null {
    if (this.isCreate) {
      // Only a title or a recipient counts as work worth asking about.
      return this.draft.title.trim() || hasRecipients(this.pending) ? 'Changes are not saved' : null;
    }
    if (this.recipientsChanged) {
      return 'You have not sent out the changes';
    }
    return this.dirty ? 'Changes are not saved' : null;
  }

  get leaveReasonText(): string {
    return this.leavePrompt ? this.translateService.instant(this.leavePrompt.messageKey) : '';
  }

  /**
   * Runs `proceed` now when nothing would be lost; otherwise asks "Kassér ændringer?" and runs it on Kassér.
   * Returns true when it ran at once.
   */
  requestLeave(proceed: () => void): boolean {
    const messageKey = this.unsavedMessageKey;
    if (!messageKey) {
      this.leavePrompt = null;
      proceed();
      return true;
    }
    this.leavePrompt = {messageKey, proceed};
    queueMicrotask(() => this.leavePromptRef?.nativeElement?.focus());
    return false;
  }

  /** Close button, Escape: true = closed; false = the discard prompt is showing. */
  requestClose(): boolean {
    return this.requestLeave(() => this.closed.emit());
  }

  /** "Kassér": drop the draft and pending recipients, then do what was asked. */
  onDiscard(): void {
    const prompt = this.leavePrompt;
    this.leavePrompt = null;
    this.onUndo();
    this.pending = {...this.current};
    this.clearQueuedPhotos();
    prompt?.proceed();
  }

  onKeepEditing(): void {
    this.leavePrompt = null;
    this.focus();
  }

  @HostListener('keydown.escape', ['$event'])
  onEscape(event: KeyboardEvent): void {
    const target = event.target as HTMLElement | null;
    // An open select or the photo dialog takes Escape itself.
    if (event.defaultPrevented || target?.closest?.('.ng-select-opened')) {
      return;
    }
    if (this.leavePrompt) {
      this.onKeepEditing();
      return;
    }
    this.requestClose();
  }

  trackById(_: number, item: {id: number}): number {
    return item.id;
  }
}
