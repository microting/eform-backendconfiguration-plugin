import {Component, EventEmitter, Input, Output} from '@angular/core';
import {AsyncPipe} from '@angular/common';
import {TranslatePipe} from '@ngx-translate/core';
import {MatIcon} from '@angular/material/icon';
import {AuthImagePipe} from 'src/app/common/pipes';
import {AdhocTaskPhotoModel} from '../../../../models';
import {BackendConfigurationPnAdhocService} from '../../../../services';

/**
 * Billeder in the side panel: the task's photos (authImage thumbnails), the create-mode queue and "Tilføj billede".
 * Presentational: the panel uploads, asks "Slet billede?" and removes.
 */
@Component({
  selector: 'app-adhoc-panel-photos',
  imports: [AsyncPipe, TranslatePipe, MatIcon, AuthImagePipe],
  template: `
    <div class="adhoc-panel__photos">
      @for (photo of photos; track photo.id) {
        <span class="adhoc-photo" [id]="'adhocPanelPhoto-' + photo.id">
          <img [src]="photoUrl(photo) | authImage | async" alt="" (click)="view.emit(photo)" />
          @if (!disabled) {
            <button type="button" class="adhoc-photo__remove" [id]="'adhocPanelPhotoRemove-' + photo.id"
                    [attr.aria-label]="'Remove picture' | translate" (click)="remove.emit(photo)">
              <mat-icon>close</mat-icon>
            </button>
          }
        </span>
      }
      @for (queued of queued; track queued.url; let i = $index) {
        <span class="adhoc-photo" [id]="'adhocPanelQueuedPhoto-' + i">
          <img [src]="queued.url" alt="" />
          <button type="button" class="adhoc-photo__remove" [id]="'adhocPanelQueuedPhotoRemove-' + i"
                  [attr.aria-label]="'Remove picture' | translate" (click)="removeQueued.emit(i)">
            <mat-icon>close</mat-icon>
          </button>
        </span>
      }
      @if (!disabled) {
        <button type="button" class="adhoc-photo adhoc-photo--add" id="adhocPanelPhotoAdd"
                [attr.aria-label]="'Add picture' | translate" (click)="photoInput.click()">
          <mat-icon>add_photo_alternate</mat-icon>
        </button>
      }
      <input #photoInput type="file" id="adhocPanelPhotoInput" accept="image/*" multiple hidden
             (change)="onFiles($event)" />
    </div>
  `,
})
export class AdhocPanelPhotosComponent {
  @Input() photos: AdhocTaskPhotoModel[] = [];
  @Input() queued: {url: string}[] = [];
  @Input() disabled = false;
  @Output() add = new EventEmitter<File[]>();
  @Output() remove = new EventEmitter<AdhocTaskPhotoModel>();
  @Output() removeQueued = new EventEmitter<number>();
  @Output() view = new EventEmitter<AdhocTaskPhotoModel>();

  constructor(private adhocService: BackendConfigurationPnAdhocService) {}

  photoUrl(photo: AdhocTaskPhotoModel): string {
    return this.adhocService.photoUrl(photo.id);
  }

  onFiles(event: Event): void {
    const input = event.target as HTMLInputElement;
    const files = Array.from(input.files ?? []);
    input.value = '';
    if (files.length) {
      this.add.emit(files);
    }
  }
}
