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
import {NgFor, NgIf} from '@angular/common';
import {FormsModule} from '@angular/forms';
import {MatDialog} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {MatIcon} from '@angular/material/icon';
import {MatIconButton} from '@angular/material/button';
import {MatCheckbox} from '@angular/material/checkbox';
import {MatFormField, MatLabel} from '@angular/material/form-field';
import {MatMenu, MatMenuItem, MatMenuTrigger} from '@angular/material/menu';
import {MtxSelect, MtxSelectOptionTemplate} from '@ng-matero/extensions/select';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {ToastrService} from 'ngx-toastr';
import {Gallery, GalleryItem, ImageItem} from 'ng-gallery';
import {Lightbox} from 'ng-gallery/lightbox';
import {Observable, Subscription, forkJoin, from, of} from 'rxjs';
import {catchError, concatMap, finalize, toArray} from 'rxjs/operators';
import {dialogConfigHelper} from 'src/app/common/helpers';
import {OperationDataResult} from 'src/app/common/models';
import {
  AdhocAreaModel,
  AdhocFolderModel,
  AdhocGroupModel,
  AdhocMeModel,
  AdhocTaskModel,
  AdhocTaskPhotoModel,
  AdhocTaskSource,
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
import {AdhocConfirmBarComponent} from '../adhoc-confirm-bar/adhoc-confirm-bar.component';
import {AdhocPanelPhotosComponent} from '../adhoc-panel-photos/adhoc-panel-photos.component';
import {
  AdhocDeadlineValue,
  AdhocPanelActions,
  AdhocPanelDraft,
  AdhocRecipients,
  buildCreateModel,
  buildUpdateModel,
  draftFromTask,
  emptyRecipients,
  formatTenantStamp,
  formatToastDeadline,
  hasRecipients,
  isDraftDirty,
  isLeaderish,
  isOk,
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

/** A leave (close, another row, a footer action, a route change) waiting for "Kassér" (controller ruling O4). */
interface AdhocLeavePrompt {
  messageKey: string;
  proceed: () => void;
  stay?: () => void;
}

/** The busy flags `run` sets while a request is in flight (one request per click). */
type AdhocBusyFlag = 'saving' | 'creating' | 'dispatching' | 'commentSending' | 'deleting';

/**
 * The M6 side panel (spec §18 Web 2-4): a 380 px `aside` beside the list, not a dialog. Fields are a draft
 * (Fortryd / Gem with expectedEditVersion); Mappe, photos and comments apply at once; recipients stay pending until
 * Udsend. State is component state (O2): only the panel reads it and a draft must not outlive it. Every answer that
 * arrives after the panel moved on to another task is dropped (`ifStillOpen`).
 */
@Component({
  selector: 'app-adhoc-task-panel',
  imports: [
    NgIf,
    NgFor,
    FormsModule,
    TranslatePipe,
    MatIcon,
    MatIconButton,
    MatCheckbox,
    MatFormField,
    MatLabel,
    MatMenu,
    MatMenuItem,
    MatMenuTrigger,
    MtxSelect,
    MtxSelectOptionTemplate,
    AdhocPanelCommentsComponent,
    AdhocDeadlinePickerComponent,
    AdhocAssigneeBoxComponent,
    AdhocConfirmBarComponent,
    AdhocPanelPhotosComponent,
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

  task: AdhocTaskModel | null = null;
  me: AdhocMeModel | null = null;
  base: AdhocPanelDraft = draftFromTask(null);
  draft: AdhocPanelDraft = draftFromTask(null);
  actions: AdhocPanelActions = NO_ACTIONS;
  /** The saved recipients and the pending ones (Tildelt). */
  current: AdhocRecipients = emptyRecipients();
  pending: AdhocRecipients = emptyRecipients();
  saving = false;
  creating = false;
  dispatching = false;
  commentSending = false;
  deleting = false;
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

  /** Every subscription; finished ones leave the bag by themselves (RxJS parentage). */
  private subs = new Subscription();
  private loadSub?: Subscription;
  private historySub?: Subscription;
  private liveSub?: Subscription;
  /** Property reference data: a newer property cancels the older one's answers. */
  private areasSub?: Subscription;
  private recipientsDataSub?: Subscription;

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

  // -----------------------------------------------------------------
  // Derived state
  // -----------------------------------------------------------------

  get isCreate(): boolean {
    return this.mode === 'create';
  }

  /** Phase 6: the task is a follow-up from an inspection (the source box shows). */
  get isControlFollowUp(): boolean {
    return !this.isCreate && this.task?.source === AdhocTaskSource.Control;
  }

  /** Phase 6: the red "Snarest" chip beside "Udfør senest". */
  get isAsap(): boolean {
    return !this.isCreate && !!this.task?.asap;
  }

  get dirty(): boolean {
    return isDraftDirty(this.base, this.draft);
  }

  get recipientsChanged(): boolean {
    return recipientDiff(this.current, this.pending).changed;
  }

  get hasPending(): boolean {
    return hasRecipients(this.pending);
  }

  get createLabelKey(): string {
    return this.hasPending ? 'Create and send out' : 'Create task';
  }

  /** A draft change other than the deadline: Udsend waits for Gem or Fortryd (O5, one request per action). */
  get otherFieldsDirty(): boolean {
    return this.dirty && !isOnlyDeadlineDirty(this.base, this.draft);
  }

  get canSendDispatch(): boolean {
    return this.hasPending && !this.dispatching && !this.otherFieldsDirty;
  }

  get canCreate(): boolean {
    return !this.creating && !!this.draft.title.trim() && this.draft.propertyId != null;
  }

  get isToDistribute(): boolean {
    return !!this.task && adhocEffectiveStatus(this.task) === AdhocTaskStatus.ToDistribute;
  }

  /** The Udsend block's hint: unsaved fields first, else the advisory one on fordel (Q8). */
  get dispatchHintKey(): string | null {
    if (this.otherFieldsDirty) {
      return 'Save or undo the changes first.';
    }
    if (this.isToDistribute && (!this.hasPending || !this.draft.deadline.date)) {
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

  /** The comment typed but not sent yet (Udsend posts it; leaving would lose it). */
  private get typedComment(): string {
    return this.commentsRef?.text?.trim() ?? '';
  }

  // -----------------------------------------------------------------
  // Lifecycle
  // -----------------------------------------------------------------

  ngOnInit(): void {
    if (!this.adhocStateService.properties?.length) {
      this.subs.add(this.adhocStateService.loadProperties().subscribe(() => this.preselectProperty()));
    }
    if (!this.adhocStateService.tags?.length) {
      this.subs.add(this.adhocStateService.loadTags().subscribe());
    }
    this.subs.add(this.adhocStateService.getMe().subscribe((me) => {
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
    this.historySub?.unsubscribe();
    this.liveSub?.unsubscribe();
    // A waiting route guard must get its answer: the panel going away means the leave does not happen here.
    this.leavePrompt?.stay?.();
    this.leavePrompt = null;
    this.clearQueuedPhotos();
    this.loadSub?.unsubscribe();
    this.areasSub?.unsubscribe();
    this.recipientsDataSub?.unsubscribe();
    this.subs.unsubscribe();
  }

  /** Focus moves into the panel when it opens or switches task. */
  focus(): void {
    this.panelRoot?.nativeElement?.focus();
  }

  private open(): void {
    this.leavePrompt?.stay?.();
    this.leavePrompt = null;
    this.deleteConfirm = false;
    this.newTagName = '';
    if (this.isCreate) {
      this.startCreate();
    } else if (this.taskId != null) {
      this.task = this.task?.id === this.taskId ? this.task : null;
      this.reload(this.taskId);
    }
    queueMicrotask(() => this.focus());
  }

  /** Runs `fn` only while the panel still shows `taskId` (a late answer for another task is dropped). */
  private ifStillOpen(taskId: number, fn: () => void): void {
    if (!this.isCreate && this.task?.id === taskId) {
      fn();
    }
  }

  /** One request at a time per `flag` (double clicks send once); the flag clears however the request ends. */
  private run<T>(flag: AdhocBusyFlag, request: () => Observable<T>, next: (res: T) => void): void {
    if (this[flag]) {
      return;
    }
    this[flag] = true;
    this.subs.add(request().pipe(finalize(() => (this[flag] = false))).subscribe({next, error: () => undefined}));
  }

  /**
   * GET {id}. `keepDraft`: a refusal (edit_conflict or another) takes the server's task, base, recipients and
   * version but keeps what the user typed and picked, so Gem / Udsend can be tried again on the new version.
   */
  private reload(taskId: number, keepDraft = false): void {
    this.loadSub?.unsubscribe();
    this.loadSub = this.adhocService.getTask(taskId).subscribe((res) => {
      if (isOk(res) && this.taskId === taskId && !this.isCreate) {
        this.applyTask(res.model, keepDraft);
      }
    });
  }

  /** A task from the server: the base, saved recipients and folder; the draft and pending ones unless kept. */
  private applyTask(task: AdhocTaskModel, keepDraft = false, fromWrite = false): void {
    const sameTask = this.task?.id === task.id;
    // A write answer has no events: keep the shown Historik and "Set af" until refreshHistory replaces them.
    this.task = fromWrite && sameTask ? {...task, events: this.task.events, seenBy: this.task.seenBy} : task;
    this.base = draftFromTask(task);
    this.current = recipientsOf(task);
    if (!keepDraft || !sameTask) {
      this.draft = draftFromTask(task);
      this.pending = recipientsOf(task);
      // The work the prompt asked about is gone: whoever waits on it stays.
      this.leavePrompt?.stay?.();
      this.leavePrompt = null;
    }
    this.folderValue = task.folderId ?? NO_FOLDER;
    this.loadAreas(this.draft.propertyId);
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

  /**
   * Write answers (PUT, comment, photo, move, archive/restore) carry no events - only GET {id} does (WS-H ruling) - so
   * after each one the panel fetches the task again and takes its Historik and "Set af" only; the draft, the
   * pending recipients and the version the draft started from stay as they are.
   */
  private refreshHistory(taskId: number): void {
    this.historySub?.unsubscribe();
    this.historySub = this.adhocService.getTask(taskId).subscribe((res) => {
      if (isOk(res)) {
        this.ifStillOpen(taskId, () => {
          this.task = {...this.task, events: res.model.events, seenBy: res.model.seenBy};
          this.rebuildHistory();
        });
      }
    });
  }

  /**
   * A live hint named the open task (`removed`: the server says it left the property's list). Quiet GET: no loader,
   * no toast, never signs out. Unsaved work keeps its draft, pending recipients and edit version - only Historik and
   * "Set af" are taken. A task that is still readable never closes the panel (it may only have moved property);
   * it closes only when it is gone and nothing is unsaved. A failed GET changes nothing.
   */
  refreshFromLive(removed: boolean): void {
    const task = this.task;
    if (this.isCreate || !task || this.saving || this.creating || this.dispatching || this.commentSending || this.deleting) {
      return;
    }
    const taskId = task.id;
    this.liveSub?.unsubscribe();
    this.liveSub = this.adhocService.getTaskQuiet(taskId).pipe(catchError(() => of(null))).subscribe((res) => {
      if (!res) {
        return;
      }
      this.ifStillOpen(taskId, () => {
        if (isOk(res)) {
          if (this.hasUnsavedWork) {
            this.task = {...this.task, events: res.model.events, seenBy: res.model.seenBy};
            this.rebuildHistory();
          } else {
            this.applyTask(res.model);
          }
        } else if (removed && !this.hasUnsavedWork) {
          this.closed.emit();
        }
      });
    });
  }

  /** An empty create draft: the folder selected in the tree, the only property when there is just one. */
  private startCreate(): void {
    this.loadSub?.unsubscribe();
    this.task = null;
    this.base = draftFromTask(null);
    this.draft = draftFromTask(null);
    this.current = emptyRecipients();
    this.pending = emptyRecipients();
    this.draftFolderId = this.defaultFolderId ?? null;
    this.folderValue = this.draftFolderId ?? NO_FOLDER;
    this.clearQueuedPhotos();
    this.loadAreas(null);
    this.loadRecipientsData(null);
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
    this.areasSub?.unsubscribe();
    if (propertyId == null) {
      this.areas = [];
      return;
    }
    this.areasSub = this.adhocStateService.getAreasForProperty(propertyId).subscribe((areas) => (this.areas = areas));
  }

  /** Workers and groups of the property the recipients belong to (Tildelt, Historik names). */
  private loadRecipientsData(propertyId: number | null): void {
    this.recipientsDataSub?.unsubscribe();
    if (propertyId == null) {
      this.workers = [];
      this.groups = [];
      this.rebuildHistory();
      return;
    }
    this.recipientsDataSub = forkJoin([
      this.adhocStateService.getWorkersForProperty(propertyId),
      this.adhocStateService.getGroupsForProperty(propertyId),
    ]).subscribe(([workers, groups]) => {
      this.workers = workers;
      this.groups = groups;
      this.rebuildHistory();
    });
  }

  // -----------------------------------------------------------------
  // Draft
  // -----------------------------------------------------------------

  patchDraft(partial: Partial<AdhocPanelDraft>): void {
    this.draft = {...this.draft, ...partial};
  }

  /** Changing Ejendom clears Område (O3). */
  onPropertyChange(propertyId: number | null): void {
    this.patchDraft({propertyId, areaId: null});
    this.loadAreas(propertyId);
    if (this.isCreate) {
      // Recipients belong to a property: a new one starts empty.
      this.pending = emptyRecipients();
      this.loadRecipientsData(propertyId);
    }
  }

  onDeadlineChange(deadline: AdhocDeadlineValue): void {
    this.patchDraft({deadline});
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
    this.patchDraft({tagIds});
  }

  /** "Ny etiket" + "Tilføj": a global tag (leaders only, Q15), selected in the draft. */
  onCreateTag(): void {
    const name = this.newTagName.trim();
    if (!name) {
      return;
    }
    this.subs.add(this.adhocService.createTag(name).subscribe((res) => {
      if (isOk(res)) {
        this.newTagName = '';
        this.patchDraft({tagIds: [...this.draft.tagIds, res.model.id]});
        this.subs.add(this.adhocStateService.loadTags().subscribe());
      }
    }));
  }

  onUndo(): void {
    this.draft = {...this.base, tagIds: [...this.base.tagIds], deadline: {...this.base.deadline}};
    this.loadAreas(this.draft.propertyId);
  }

  /** Gem: PUT with the version the draft started from; a refusal keeps the draft (one message, then the new version). */
  onSave(): void {
    if (!this.task || !this.actions.canEdit || !this.dirty) {
      return;
    }
    const task = this.task;
    this.run('saving', () => this.adhocService.updateTask(task.id, buildUpdateModel(task, this.draft)), (res) => {
      if (!isOk(res)) {
        this.onRefused(res?.message, task.id);
        return;
      }
      this.changed.emit();
      this.ifStillOpen(task.id, () => {
        // Gem never sends recipients: pending changes wait for Udsend (W24).
        const pending = this.pending;
        this.applyTask(res.model, false, true);
        this.pending = pending;
        this.refreshHistory(task.id);
      });
    });
  }

  /** edit_conflict or another refusal: exactly one message; the panel takes the server's version, the draft stays. */
  private onRefused(message: string | undefined, taskId: number): void {
    if (message === EDIT_CONFLICT) {
      this.toastrService.error(this.translateService.instant('AdhocEditConflictKept'));
    } else if (message) {
      this.toastrService.error(message);
    }
    this.ifStillOpen(taskId, () => this.reload(taskId, true));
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
   * Udsend: the pending recipients, the draft's deadline when it changed (a removed one as clearDeadline; null alone
   * keeps it), the comment being typed and the version the edit started from. One request per click; the green toast
   * carries the server's text.
   */
  onDispatch(): void {
    if (!this.task || !this.actions.canDispatch || !this.canSendDispatch) {
      return;
    }
    const task = this.task;
    const deadlineChanged = isOnlyDeadlineDirty(this.base, this.draft);
    const deadline = this.draft.deadline;
    this.run('dispatching', () => this.adhocService.dispatchTask(task.id, {
      siteIds: [...this.pending.siteIds],
      groupIds: [...this.pending.groupIds],
      deadlineDate: deadlineChanged ? deadline.date : null,
      deadlineTimeMinutes: deadlineChanged && deadline.date ? deadline.timeMinutes : null,
      clearDeadline: deadlineChanged && !deadline.date,
      comment: this.typedComment || null,
      expectedEditVersion: task.editVersion ?? 0,
      clientRequestId: newClientRequestId(),
    }), (res) => {
      if (!isOk(res)) {
        this.onRefused(res?.message, task.id);
        return;
      }
      const toast = res.model.toast;
      if (toast?.key) {
        this.toastrService.success(this.translateService.instant(toast.key, toast), '', {timeOut: 5000});
      }
      this.changed.emit();
      // Nothing is pending any more: close without asking, unless the panel already shows another task.
      this.ifStillOpen(task.id, () => this.closed.emit());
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
    const revert = () => this.ifStillOpen(taskId, () => (this.folderValue = previous ?? NO_FOLDER));
    this.subs.add(this.foldersService.moveTasks({taskIds: [taskId], folderId}).subscribe({
      next: (res) => {
        if (!res?.success) {
          revert();
          return;
        }
        this.changed.emit();
        this.ifStillOpen(taskId, () => {
          this.task = {...this.task, folderId};
          this.refreshHistory(taskId);
        });
      },
      error: revert,
    }));
  }

  // -----------------------------------------------------------------
  // Photos (explicit add/remove, §10.3)
  // -----------------------------------------------------------------

  onAddPhotos(files: File[]): void {
    if (this.isCreate) {
      this.queuedPhotos = [...this.queuedPhotos, ...files.map((file) => ({file, url: URL.createObjectURL(file)}))];
      return;
    }
    if (!this.task) {
      return;
    }
    const taskId = this.task.id;
    for (const file of files) {
      this.subs.add(this.adhocService.uploadPhoto(taskId, file).subscribe((res) => {
        if (!isOk(res)) {
          return;
        }
        this.changed.emit();
        this.ifStillOpen(taskId, () => {
          this.task = {...this.task, photos: [...this.task.photos, res.model]};
          this.refreshHistory(taskId);
        });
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
      this.subs.add(this.adhocService.removePhoto(taskId, photo.id).subscribe((res) => {
        if (!isOk(res)) {
          return;
        }
        this.changed.emit();
        this.ifStillOpen(taskId, () => {
          this.task = {...this.task, photos: res.model.photos};
          this.refreshHistory(taskId);
        });
      }));
    });
  }

  /** A queued (create-mode) photo goes after the same confirm. */
  onRemoveQueuedPhoto(index: number): void {
    this.confirmPhotoDelete(() => this.removeQueuedPhoto(index));
  }

  private confirmPhotoDelete(remove: () => void): void {
    this.subs.add(this.dialog
      .open(AdhocPhotoDeleteModalComponent, {...dialogConfigHelper(this.overlay), disableClose: false, role: 'alertdialog'})
      .afterClosed()
      .subscribe((confirmed) => confirmed && remove()));
  }

  removeQueuedPhoto(index: number): void {
    URL.revokeObjectURL(this.queuedPhotos[index].url);
    this.queuedPhotos = this.queuedPhotos.filter((_, i) => i !== index);
  }

  private clearQueuedPhotos(): void {
    this.queuedPhotos.forEach((p) => URL.revokeObjectURL(p.url));
    this.queuedPhotos = [];
  }

  onViewPhotos(start: AdhocTaskPhotoModel): void {
    const photos = this.photos;
    this.subs.add(forkJoin(photos.map((p) => this.adhocService.getPhotoBlob(p.id))).subscribe((blobs) => {
      const items: GalleryItem[] = blobs.map((blob) => {
        const url = URL.createObjectURL(blob);
        return new ImageItem({src: url, thumb: url});
      });
      this.gallery.ref('lightbox', {counter: items.length > 1, counterPosition: 'bottom'}).load(items);
      this.lightbox.open(Math.max(0, photos.findIndex((p) => p.id === start.id)));
    }));
  }

  // -----------------------------------------------------------------
  // Comments (apply at once)
  // -----------------------------------------------------------------

  onSendComment(text: string): void {
    if (!this.task) {
      return;
    }
    const taskId = this.task.id;
    this.run('commentSending', () => this.adhocService.addComment(taskId, text), (res) => {
      if (isOk(res)) {
        this.ifStillOpen(taskId, () => {
          this.absorb(res.model);
          this.refreshHistory(taskId);
        });
      }
    });
  }

  // -----------------------------------------------------------------
  // Create mode (Web 3)
  // -----------------------------------------------------------------

  /**
   * One POST with the recipients (the server makes it fordel, or ny + Dispatched), then the queued photos in order,
   * then the toast composed from the J9 keys. A refusal keeps the panel open (its message came from ApiBaseService).
   * When a photo upload fails the task exists already: the panel moves on to it and says so.
   */
  onCreate(): void {
    if (!this.canCreate) {
      return;
    }
    const draft = this.draft;
    const recipients = this.pending;
    this.creating = true;
    this.subs.add(this.adhocService
      .createTask(buildCreateModel(draft, recipients, this.draftFolderId, newClientRequestId()))
      .subscribe({
        next: (res) => {
          if (!isOk(res)) {
            this.creating = false;
            return;
          }
          const created = res.model;
          this.subs.add(this.uploadQueuedPhotos(created.id).subscribe((allUploaded) => {
            this.creating = false;
            this.changed.emit();
            if (!this.isCreate) {
              return;
            }
            this.showCreatedToast(created, draft, recipients);
            this.clearQueuedPhotos();
            if (allUploaded) {
              this.closed.emit();
              return;
            }
            this.toastrService.error(this.translateService.instant('The task was created, but a picture could not be uploaded.'));
            // Nothing unsaved is left in create mode, so the switch to the new task asks nothing.
            this.startCreate();
            this.openTask.emit(created.id);
          }));
        },
        error: () => (this.creating = false),
      }));
  }

  /** Uploads the queue in order; answers whether every file made it. */
  private uploadQueuedPhotos(taskId: number): Observable<boolean> {
    if (!this.queuedPhotos.length) {
      return of(true);
    }
    return from(this.queuedPhotos.map((p) => p.file)).pipe(
      concatMap((file) => this.adhocService.uploadPhoto(taskId, file).pipe(catchError(() => of(null)))),
      toArray(),
      concatMap((results) => of(results.every((r) => !!r?.success)))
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
      this.subs.add(this.dialog
        .open(AdhocCompleteModalComponent, dialogConfigHelper(this.overlay, {id: task.id, propertyId: task.propertyId, title: task.title}))
        .afterClosed()
        .subscribe((done) => {
          if (done) {
            this.changed.emit();
            this.ifStillOpen(task.id, () => this.reload(task.id));
          }
        }));
    });
  }

  onArchive(): void {
    this.lifecycle((id) => this.adhocService.archiveTask(id));
  }

  onRestore(): void {
    this.lifecycle((id) => this.adhocService.restoreTask(id));
  }

  private lifecycle(request: (taskId: number) => Observable<OperationDataResult<AdhocTaskModel>>): void {
    this.requestLeave(() => {
      if (!this.task) {
        return;
      }
      const taskId = this.task.id;
      this.subs.add(request(taskId).subscribe((res) => {
        if (!isOk(res)) {
          return;
        }
        this.changed.emit();
        this.ifStillOpen(taskId, () => {
          this.applyTask(res.model, false, true);
          this.refreshHistory(taskId);
        });
      }));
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
    const taskId = this.task.id;
    this.run('deleting', () => this.adhocService.deleteTask(taskId), (res) => {
      if (!res?.success) {
        return;
      }
      this.changed.emit();
      this.ifStillOpen(taskId, () => {
        this.deleteConfirm = false;
        this.closed.emit();
      });
    });
  }

  /** "…" > Kopiér opgave: the copy modal, then the panel opens on the copy. */
  onCopy(): void {
    this.requestLeave(() => {
      const task = this.task;
      if (!task) {
        return;
      }
      this.subs.add(this.dialog
        .open(AdhocCopyModalComponent, dialogConfigHelper(this.overlay, {id: task.id, title: task.title}))
        .afterClosed()
        .subscribe((copy: AdhocTaskModel | false) => {
          if (copy) {
            this.changed.emit();
            this.openTask.emit(copy.id);
          }
        }));
    });
  }

  // -----------------------------------------------------------------
  // Leaving the panel (controller ruling O4: confirm "Kassér ændringer?", not a hard block)
  // -----------------------------------------------------------------

  /** Why leaving would lose work, or null when nothing is unsaved. */
  get unsavedMessageKey(): string | null {
    if (this.isCreate) {
      // Only a title or a recipient counts as work worth asking about.
      return this.draft.title.trim() || this.hasPending ? 'Changes are not saved' : null;
    }
    if (this.recipientsChanged) {
      return 'You have not sent out the changes';
    }
    if (this.dirty) {
      return 'Changes are not saved';
    }
    return this.typedComment ? 'Your comment is not sent' : null;
  }

  get hasUnsavedWork(): boolean {
    return this.unsavedMessageKey != null;
  }

  get leaveReasonText(): string {
    return this.leavePrompt ? this.translateService.instant(this.leavePrompt.messageKey) : '';
  }

  /**
   * Runs `proceed` now when nothing would be lost; otherwise asks "Kassér ændringer?" and runs it on Kassér, or
   * `stay` on Annullér (a router guard waits for one of them). Returns true when it ran at once.
   */
  requestLeave(proceed: () => void, stay?: () => void): boolean {
    const messageKey = this.unsavedMessageKey;
    // A newer question replaces an older one: the older asker stays where it is.
    this.leavePrompt?.stay?.();
    if (!messageKey) {
      this.leavePrompt = null;
      proceed();
      return true;
    }
    this.leavePrompt = {messageKey, proceed, stay};
    return false;
  }

  /** Close button, Escape: true = closed; false = the discard prompt is showing. */
  requestClose(): boolean {
    return this.requestLeave(() => this.closed.emit());
  }

  /** "Kassér": drop the draft, pending recipients, typed comment and queued photos, then do what was asked. */
  onDiscard(): void {
    const prompt = this.leavePrompt;
    this.leavePrompt = null;
    this.onUndo();
    this.pending = {...this.current};
    if (this.commentsRef) {
      this.commentsRef.text = '';
    }
    this.clearQueuedPhotos();
    prompt?.proceed();
  }

  onKeepEditing(): void {
    const prompt = this.leavePrompt;
    this.leavePrompt = null;
    prompt?.stay?.();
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

  /** Reload or closing the tab with unsaved work: the browser asks (it shows its own text). */
  @HostListener('window:beforeunload', ['$event'])
  onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.hasUnsavedWork) {
      event.preventDefault();
      event.returnValue = '';
    }
  }

  trackById(_: number, item: {id: number}): number {
    return item.id;
  }
}
