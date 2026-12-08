import {Component, Inject, OnDestroy, OnInit, ViewEncapsulation} from '@angular/core';
import {FormBuilder, FormGroup, Validators, FormsModule, ReactiveFormsModule} from '@angular/forms';
import {MAT_DIALOG_DATA, MatDialog, MatDialogRef, MatDialogTitle, MatDialogContent, MatDialogActions} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {dialogConfigHelper} from 'src/app/common/helpers';
import {Gallery, GalleryItem, ImageItem} from 'ng-gallery';
import {Lightbox} from 'ng-gallery/lightbox';
import {Observable, Subscription, forkJoin, from, of} from 'rxjs';
import {concatMap, last, map, switchMap, takeWhile, toArray} from 'rxjs/operators';
import {ToastrService} from 'ngx-toastr';
import {TranslateService} from '@ngx-translate/core';
import {format} from 'date-fns';
import {AutoUnsubscribe} from 'ngx-auto-unsubscribe';
import {PARSING_DATE_FORMAT} from 'src/app/common/const';
import {
  AdhocAreaModel,
  AdhocTaskCreateModel,
  AdhocTaskModel,
  AdhocTaskPhotoModel,
  AdhocWorkerModel,
} from '../../../../models';
import {BackendConfigurationPnAdhocService} from '../../../../services';
import {AdhocStateService} from '../store';
import {adhocEventText, adhocEventTypeName, isVisibleAdhocEvent, resolvePropertyName, resolveWorkerName} from '../../adhoc-display.util';
import {AdhocPhotoDeleteModalComponent} from '../adhoc-photo-delete-modal/adhoc-photo-delete-modal.component';
import {NgIf, NgFor, AsyncPipe, DatePipe} from '@angular/common';
import {TranslatePipe} from '@ngx-translate/core';
import {MatIcon} from '@angular/material/icon';
import {MatIconButton, MatButton} from '@angular/material/button';
import {MatFormField, MatLabel, MatSuffix} from '@angular/material/form-field';
import {MatInput} from '@angular/material/input';
import {MtxSelect} from '@ng-matero/extensions/select';
import {MatDatepicker, MatDatepickerInput, MatDatepickerToggle} from '@angular/material/datepicker';
import {MatCheckbox} from '@angular/material/checkbox';
import {MatChip} from '@angular/material/chips';
import {AuthImagePipe} from 'src/app/common/pipes';
import {MatButtonToggleGroup, MatButtonToggle} from '@angular/material/button-toggle';

export type AdhocTaskDrawerMode = 'create' | 'view' | 'edit';

/** The REST message of an `AdhocPreconditionException("edit_conflict")`. */
const EDIT_CONFLICT = 'edit_conflict';

export interface AdhocTaskDrawerData {
  mode: AdhocTaskDrawerMode;
  task?: AdhocTaskModel;
}

/**
 * `MatDialogRef.afterClosed()`'s result shape (M5/F8): a plain `true` means
 * "task was created/updated - reload the table"; the `{action: 'complete'}`
 * variant is emitted by the drawer's own "Udfør opgave" button so the
 * caller (AdhocContainerComponent/AdhocHistoryComponent) can chain
 * `AdhocCompleteModalComponent` on top without this component needing to
 * know that modal exists.
 */
export type AdhocTaskDrawerCloseResult = boolean | {action: 'complete'; task: AdhocTaskModel};

/** 08:00 - the mockup's default reminder time for both deadline and first-visibility reminders. */
const DEFAULT_REMINDER_MINUTES = 8 * 60;

function minutesToTime(minutes: number): string {
  const h = Math.floor(minutes / 60).toString().padStart(2, '0');
  const m = (minutes % 60).toString().padStart(2, '0');
  return `${h}:${m}`;
}

function timeToMinutes(time: string): number {
  const [h, m] = (time || '08:00').split(':').map((v) => parseInt(v, 10) || 0);
  return h * 60 + m;
}

/**
 * "Ny opgave"/"Vis opgave"/"Rediger opgave" side drawer (M5/F7) - a
 * right-anchored, full-height MatDialog (see the `dialogConfigHelper`-style
 * config the callers - AdhocContainerComponent/AdhocTableComponent - open
 * this with: `position: {top: '0', right: '0'}, height: '100vh'`).
 *
 * Three modes: `create` (Opret opgave), `view` (read-only, closes via ×
 * only) and `edit` (Opdater opgave). Three always-visible flat sections
 * (calendar-module "gcal" idiom - icon-led `gcal-row`s, no expansion
 * panels) mirroring the mobile form / mockup `#ny-opgave-drawer`:
 * "Ejendom og opgave" (property/area/title/description/urgent/tags/photos/
 * comments), "Tildel til personer" (worker chips + executionRule +
 * assignment log - NO teams), "Udfør senest og visning første gang"
 * (deadline/visibleFrom + reminders).
 */
@AutoUnsubscribe()
@Component({
  selector: 'app-adhoc-task-drawer',
  imports: [NgIf, NgFor, AsyncPipe, DatePipe, FormsModule, ReactiveFormsModule, TranslatePipe, MatIcon, MatIconButton, MatButton, MatFormField, MatLabel, MatSuffix, MatInput, MtxSelect, MatDialogTitle, MatDialogContent, MatDialogActions, MatDatepicker, MatDatepickerInput, MatDatepickerToggle, MatCheckbox, MatChip, AuthImagePipe, MatButtonToggleGroup, MatButtonToggle],
  templateUrl: './adhoc-task-drawer.component.html',
  styleUrls: ['./adhoc-task-drawer.component.scss'],
  // The overlay pane (`.adhoc-drawer-panel`, set via MatDialogConfig.panelClass
  // by callers) lives outside this component's own DOM subtree, so the
  // right-anchor/full-height rules in the stylesheet need global scope to
  // reach it - hence ViewEncapsulation.None instead of the default.
  encapsulation: ViewEncapsulation.None,
})
export class AdhocTaskDrawerComponent implements OnInit, OnDestroy {
  mode: AdhocTaskDrawerMode;
  task: AdhocTaskModel | null;

  form: FormGroup;
  tagIds: number[] = [];
  assignedWorkerIds: number[] = [];
  executionRule = 0;
  areas: AdhocAreaModel[] = [];
  workers: AdhocWorkerModel[] = [];
  removedPhotoIds = new Set<number>();
  queuedPhotoFiles: File[] = [];
  queuedPhotoPreviews: string[] = [];
  newTagName = '';
  newCommentText = '';
  saving = false;
  /** Historik (spec §14): one row per shown event, `type` is the event name (the row's data-type). */
  historyRows: {type: string; text: string}[] = [];

  propertyChangeSub$: Subscription;
  saveSub$: Subscription;
  addCommentSub$: Subscription;
  createTagSub$: Subscription;
  uploadPhotoSub$: Subscription;
  viewPhotosSub$: Subscription;
  photoDeleteSub$: Subscription;
  historySub$: Subscription;

  constructor(
    public dialogRef: MatDialogRef<AdhocTaskDrawerComponent, AdhocTaskDrawerCloseResult>,
    @Inject(MAT_DIALOG_DATA) public data: AdhocTaskDrawerData,
    private fb: FormBuilder,
    public adhocStateService: AdhocStateService,
    private adhocService: BackendConfigurationPnAdhocService,
    public gallery: Gallery,
    public lightbox: Lightbox,
    private dialog: MatDialog,
    private overlay: Overlay,
    private toastrService: ToastrService,
    private translateService: TranslateService,
  ) {
    this.mode = data.mode;
    this.task = data.task ?? null;
  }

  /** Tasks with events show Historik; the legacy assignment log stays for a task without any (never after S3). */
  get hasHistory(): boolean {
    return !!this.task?.events?.length;
  }

  get readonly(): boolean {
    return this.mode === 'view';
  }

  get isCreate(): boolean {
    return this.mode === 'create';
  }

  get visiblePhotos(): AdhocTaskPhotoModel[] {
    return (this.task?.photos ?? []).filter((p) => !this.removedPhotoIds.has(p.id));
  }

  /**
   * #1086: the tags row (heading + chips + picker) renders only when there is
   * something to show or edit - always in create/edit mode (the picker must
   * stay reachable), but in view mode only when the task actually has tags.
   */
  get showTagsSection(): boolean {
    return this.tagIds.length > 0 || !this.readonly;
  }

  /** "Udfør opgave" (M5/F8) is offered from view/edit mode on any open (not completed, not archived) task. */
  get canComplete(): boolean {
    return !this.isCreate && !!this.task && !this.task.completed && !this.task.archived;
  }

  ngOnInit(): void {
    this.buildForm();
  }

  private buildForm(): void {
    this.propertyChangeSub$?.unsubscribe();
    this.form = this.fb.group({
      propertyId: [this.task?.propertyId ?? null, Validators.required],
      areaId: [this.task?.areaId ?? null],
      title: [this.task?.title ?? '', Validators.required],
      description: [this.task?.description ?? ''],
      urgent: [this.task?.urgent ?? false],
      deadline: [this.task?.deadline ? new Date(this.task.deadline) : null],
      deadlineReminder: [this.task?.deadlineReminder ?? false],
      deadlineReminderRepeat: [this.task?.deadlineReminderRepeat ?? 0],
      deadlineReminderTime: [minutesToTime(this.task?.deadlineReminderTimeMinutes ?? DEFAULT_REMINDER_MINUTES)],
      visibleFrom: [this.task?.visibleFrom ? new Date(this.task.visibleFrom) : null],
      visibleReminder: [this.task?.visibleReminder ?? false],
      visibleReminderTime: [minutesToTime(this.task?.visibleReminderTimeMinutes ?? DEFAULT_REMINDER_MINUTES)],
    });

    if (this.readonly) {
      this.form.disable();
    }

    this.tagIds = [...(this.task?.tagIds ?? [])];
    this.assignedWorkerIds = [...(this.task?.assignedWorkerIds ?? [])];
    this.executionRule = this.task?.executionRule ?? 0;

    this.loadHistory();

    const propertyId = this.form.get('propertyId').value;
    if (propertyId != null) {
      this.loadAreas(propertyId);
      this.loadWorkers(propertyId);
    }

    this.propertyChangeSub$ = this.form.get('propertyId').valueChanges.subscribe((id: number | null) => {
      this.form.patchValue({areaId: null});
      this.assignedWorkerIds = [];
      this.areas = [];
      this.workers = [];
      if (id != null) {
        this.loadAreas(id);
        this.loadWorkers(id);
      }
    });
  }

  ngOnDestroy(): void {
    this.queuedPhotoPreviews.forEach((url) => URL.revokeObjectURL(url));
  }

  /** Renders the Historik rows once GET me (viewer + tenant zone) is in. */
  private loadHistory(): void {
    const events = (this.task?.events ?? []).filter(isVisibleAdhocEvent);
    if (!events.length) {
      return;
    }
    this.historySub$ = this.adhocStateService.getMe().subscribe((me) => {
      this.historyRows = events.map((event) => ({
        type: adhocEventTypeName(event),
        text: adhocEventText(event, me, this.translateService, (id) => this.workerName(id)),
      }));
    });
  }

  private loadAreas(propertyId: number): void {
    this.adhocStateService.getAreasForProperty(propertyId).subscribe((areas) => (this.areas = areas));
  }

  private loadWorkers(propertyId: number): void {
    this.adhocStateService.getWorkersForProperty(propertyId).subscribe((workers) => (this.workers = workers));
  }

  workerName(workerId: number): string {
    return resolveWorkerName(this.workers, workerId);
  }

  /** The creator's name snapshot from the server (M6); older payloads fall back to the worker list. */
  createdByLabel(task: AdhocTaskModel | null | undefined): string {
    return task?.createdByName || this.workerName(task?.createdByWorkerId);
  }

  propertyName(propertyId: number | null | undefined): string {
    return resolvePropertyName(this.adhocStateService.properties, propertyId);
  }

  tagName(tagId: number): string {
    return this.adhocStateService.tags.find((t) => t.id === tagId)?.name ?? '';
  }

  // -----------------------------------------------------------------
  // Tags
  // -----------------------------------------------------------------

  isTagSelected(tagId: number): boolean {
    return this.tagIds.includes(tagId);
  }

  onToggleTag(tagId: number): void {
    this.tagIds = this.tagIds.includes(tagId)
      ? this.tagIds.filter((id) => id !== tagId)
      : [...this.tagIds, tagId];
  }

  onCreateTag(): void {
    const name = this.newTagName.trim();
    if (!name) {
      return;
    }
    this.createTagSub$ = this.adhocService.createTag(name).subscribe((res) => {
      if (res && res.success && res.model) {
        this.newTagName = '';
        this.tagIds = [...this.tagIds, res.model.id];
        this.adhocStateService.loadTags().subscribe();
      }
    });
  }

  // -----------------------------------------------------------------
  // Worker assignment
  // -----------------------------------------------------------------

  isWorkerAssigned(workerId: number): boolean {
    return this.assignedWorkerIds.includes(workerId);
  }

  onToggleWorker(workerId: number): void {
    this.assignedWorkerIds = this.assignedWorkerIds.includes(workerId)
      ? this.assignedWorkerIds.filter((id) => id !== workerId)
      : [...this.assignedWorkerIds, workerId];
  }

  // #1088: executionRule and assignedWorkerIds are independent fields (a
  // task can be assigned to persons AND visible to everyone, mobile
  // parity). Toggling the rule must never mutate the assignees - clearing
  // them here would silently delete named assignees server-side on save.
  onExecutionRuleChange(rule: number): void {
    this.executionRule = rule;
  }

  // -----------------------------------------------------------------
  // Photos
  // -----------------------------------------------------------------

  onFilesSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    const files = Array.from(input.files ?? []);
    input.value = '';
    if (!files.length) {
      return;
    }
    if (this.isCreate) {
      this.queuedPhotoFiles = [...this.queuedPhotoFiles, ...files];
      this.queuedPhotoPreviews = [...this.queuedPhotoPreviews, ...files.map((f) => URL.createObjectURL(f))];
      return;
    }
    // Edit mode: the task already exists server-side, so upload immediately.
    for (const file of files) {
      this.uploadPhotoSub$ = this.adhocService.uploadPhoto(this.task.id, file).subscribe((res) => {
        if (res && res.success && res.model && this.task) {
          this.task = {...this.task, photos: [...this.task.photos, res.model]};
        }
      });
    }
  }

  removeQueuedPhoto(index: number): void {
    URL.revokeObjectURL(this.queuedPhotoPreviews[index]);
    this.queuedPhotoFiles = this.queuedPhotoFiles.filter((_, i) => i !== index);
    this.queuedPhotoPreviews = this.queuedPhotoPreviews.filter((_, i) => i !== index);
  }

  removeExistingPhoto(photo: AdhocTaskPhotoModel): void {
    this.removedPhotoIds.add(photo.id);
  }

  // #1100: both delete-X flavours (existing/server-side photo, queued
  // create-mode preview) route through the "Slet billede?" confirmation
  // modal - the removal itself only runs when the user confirms.

  onDeleteExistingPhoto(photo: AdhocTaskPhotoModel): void {
    this.confirmPhotoDelete(() => this.removeExistingPhoto(photo));
  }

  onDeleteQueuedPhoto(index: number): void {
    this.confirmPhotoDelete(() => this.removeQueuedPhoto(index));
  }

  private confirmPhotoDelete(removePhoto: () => void): void {
    this.photoDeleteSub$ = this.dialog
      .open(AdhocPhotoDeleteModalComponent, {
        ...dialogConfigHelper(this.overlay),
        // Design-spec Surface 2 deviations from the module's default confirm
        // config: ESC and scrim-click cancel (dialogConfigHelper sets
        // disableClose: true), and the dialog is announced as an alertdialog.
        disableClose: false,
        role: 'alertdialog',
      })
      .afterClosed()
      .subscribe((confirmed) => {
        if (confirmed) {
          removePhoto();
        }
      });
  }

  photoUrl(photo: AdhocTaskPhotoModel): string {
    return this.adhocService.photoUrl(photo.id);
  }

  onViewPhotos(startPhoto: AdhocTaskPhotoModel): void {
    const photos = this.visiblePhotos;
    this.viewPhotosSub$ = forkJoin(photos.map((p) => this.adhocService.getPhotoBlob(p.id))).subscribe((blobs) => {
      const items: GalleryItem[] = blobs.map((blob) => {
        const url = URL.createObjectURL(blob);
        return new ImageItem({src: url, thumb: url});
      });
      const ref = this.gallery.ref('lightbox', {counter: items.length > 1, counterPosition: 'bottom'});
      ref.load(items);
      const startIndex = Math.max(0, photos.findIndex((p) => p.id === startPhoto.id));
      this.lightbox.open(startIndex);
    });
  }

  // -----------------------------------------------------------------
  // Comments
  // -----------------------------------------------------------------

  onAddComment(): void {
    const text = this.newCommentText.trim();
    if (!text || !this.task) {
      return;
    }
    this.addCommentSub$ = this.adhocService.addComment(this.task.id, text).subscribe((res) => {
      if (res && res.success && res.model) {
        this.task = res.model;
        this.newCommentText = '';
      }
    });
  }

  // -----------------------------------------------------------------
  // Save / close
  // -----------------------------------------------------------------

  private buildModel(): AdhocTaskCreateModel {
    const v = this.form.getRawValue();
    return {
      title: v.title,
      description: v.description || '',
      urgent: !!v.urgent,
      propertyId: v.propertyId,
      areaId: v.areaId ?? null,
      tagIds: [...this.tagIds],
      photoIds: this.visiblePhotos.map((p) => p.id),
      visibleFrom: v.visibleFrom ? format(v.visibleFrom, PARSING_DATE_FORMAT) : null,
      deadline: v.deadline ? format(v.deadline, PARSING_DATE_FORMAT) : null,
      visibleReminder: !!v.visibleReminder,
      deadlineReminder: !!v.deadlineReminder,
      deadlineReminderRepeat: v.deadlineReminderRepeat ?? 0,
      visibleReminderTimeMinutes: timeToMinutes(v.visibleReminderTime),
      deadlineReminderTimeMinutes: timeToMinutes(v.deadlineReminderTime),
      executionRule: this.executionRule,
      assignedWorkerIds: [...this.assignedWorkerIds],
    };
  }

  onSave(): void {
    if (this.form.invalid || this.saving) {
      this.form.markAllAsTouched();
      return;
    }
    this.saving = true;
    const model = this.buildModel();

    if (this.isCreate) {
      this.saveSub$ = this.adhocService.createTask(model).subscribe((res) => {
        if (res && res.success && res.model) {
          const taskId = res.model.id;
          if (this.queuedPhotoFiles.length) {
            this.uploadQueuedPhotos(taskId).subscribe(() => this.dialogRef.close(true));
          } else {
            this.dialogRef.close(true);
          }
        } else {
          this.saving = false;
        }
      });
      return;
    }

    if (!this.task) {
      this.saving = false;
      return;
    }
    const taskId = this.task.id;
    // The PUT goes first: an edit_conflict then leaves nothing half-applied. It leaves photos alone (photoIds null);
    // the staged deletes follow as DELETE {id}/photos/{photoId} (decision G7), which never bump editVersion.
    this.saveSub$ = this.adhocService
      .updateTask(taskId, {...model, photoIds: null, expectedEditVersion: this.task.editVersion ?? 0})
      .pipe(switchMap((res) => (res?.success ? this.removeStagedPhotos(taskId) : of(res))))
      .subscribe({
        next: (res) => {
          this.saving = false;
          if (res?.success) {
            this.dialogRef.close(true);
            return;
          }
          if (res?.message === EDIT_CONFLICT) {
            this.toastrService.error(this.translateService.instant('Task was changed by someone else'));
          } else if (res?.message) {
            this.toastrService.error(res.message);
          }
          // Saved in part or not at all: stay open on what the server holds now.
          this.reloadTask(taskId);
        },
        error: () => (this.saving = false),
      });
  }

  /**
   * Removes the staged photos one by one and stops at the first refusal (its toast comes from ApiBaseService).
   * Answers the last response, or a success when nothing was staged.
   */
  private removeStagedPhotos(taskId: number): Observable<{success: boolean; message?: string}> {
    const photoIds = [...this.removedPhotoIds];
    if (!photoIds.length) {
      return of({success: true});
    }
    return from(photoIds).pipe(
      concatMap((photoId) => this.adhocService.removePhoto(taskId, photoId)),
      takeWhile((res) => !!res?.success, true),
      last(),
      // The removal's own error toast has been shown: the drawer only reloads.
      map((res) => (res?.success ? res : {success: false}))
    );
  }

  private reloadTask(taskId: number): void {
    this.adhocService.getTask(taskId).subscribe((res) => {
      if (res && res.success && res.model) {
        this.task = res.model;
        this.removedPhotoIds = new Set<number>();
        this.buildForm();
      }
    });
  }

  /**
   * Uploads every queued (create-mode) photo file once the task exists
   * server-side. Sequenced via `concatMap` over the file list (rather than
   * `forkJoin`, which would fire them in parallel) so upload order matches
   * selection order.
   */
  private uploadQueuedPhotos(taskId: number) {
    return from(this.queuedPhotoFiles).pipe(
      concatMap((file) => this.adhocService.uploadPhoto(taskId, file)),
      toArray()
    );
  }

  onClose(): void {
    this.dialogRef.close(false);
  }

  /**
   * Closes the drawer with `{action: 'complete', task}` instead of a plain
   * boolean - AdhocContainerComponent/AdhocHistoryComponent's `afterClosed`
   * handler recognizes this shape and opens `AdhocCompleteModalComponent`
   * on top, satisfying the plan's "triggered ... from the drawer"
   * requirement (F8) without this component needing to know that modal
   * exists.
   */
  onCompleteTask(): void {
    if (!this.task) {
      return;
    }
    this.dialogRef.close({action: 'complete', task: this.task});
  }
}
