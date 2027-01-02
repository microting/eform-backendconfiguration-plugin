import {Overlay} from '@angular/cdk/overlay';
import {AsyncPipe} from '@angular/common';
import {Component, Input, OnChanges, OnDestroy, inject} from '@angular/core';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {RouterLink} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Subscription} from 'rxjs';
import {dialogConfigHelper} from 'src/app/common/helpers';
import {AuthImagePipe} from 'src/app/common/pipes';
import {
  CalendarImageLightboxComponent,
  CalendarImageLightboxData,
} from '../../../calendar/modals/calendar-image-lightbox/calendar-image-lightbox.component';
import {
  LogbookEntryPhotoModel,
  LogbookStatusEntryModel,
  LogbookStatusRowModel,
} from '../../models/compliance-logbooks.models';
import {ADHOC_TASKS_URL} from '../../models/compliance-status.models';
import {requireAnswer} from '../../services/compliance-errors';
import {ComplianceLogbookStatusService} from '../../services/compliance-logbook-status.service';
import {complianceErrorMessage} from '../../services/compliance-templates.service';

/** Shown when a logbook read fails without a reason of its own (or never answers). */
export const LOGBOOK_STATUS_LOAD_ERROR = 'Compliance logbook: The logbooks could not be loaded';

/**
 * A Copenhagen time the server sends without a zone ("2026-12-27T14:05:00"), as "dd.MM.yyyy kl. HH:mm". The host's
 * DateInterceptor reads such a string as UTC, so a Date's UTC parts are the wall-clock time; '' when unreadable.
 */
export function logbookEntryTime(value: string | Date | null | undefined): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  if (value instanceof Date) {
    return `${pad(value.getUTCDate())}.${pad(value.getUTCMonth() + 1)}.${value.getUTCFullYear()} kl. `
      + `${pad(value.getUTCHours())}:${pad(value.getUTCMinutes())}`;
  }
  const match = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})/.exec(value ?? '');
  return match ? `${match[3]}.${match[2]}.${match[1]} kl. ${match[4]}:${match[5]}` : '';
}

/**
 * Status's logbook rows, in the set table (this is one of its <tbody>, so the rows share its nine columns): the name
 * with "Logbog · udfyldes ved behov", Ejendomme, Kontrolpunkter (one per placement: a logbook is one control on each
 * property it is placed on), Udført as "n registreringer", Åbne opf. and the drill-in chevron. A logbook has no due
 * rounds, so Udført %, Ikke udført and Udført fra kontoret are "–". A row opens into one row per registration (Nr.,
 * Dato kl., Ejendom, Oprettet af, Opfølgning, Status), and a registration into its answers, comment and free photos
 * (thumbnails that open the shared image lightbox). A follow-up links to Adhoc.
 * Created by status-page only while logbooks are on, so nothing here is injected or fetched for a tenant without them.
 * A new period reloads the rows and closes them.
 */
@Component({
  selector: 'tbody[app-compliance-logbook-status-panel]',
  imports: [MatIcon, RouterLink, TranslatePipe, AsyncPipe, AuthImagePipe],
  templateUrl: './logbook-status-panel.component.html',
})
export class ComplianceLogbookStatusPanelComponent implements OnChanges, OnDestroy {
  private service = inject(ComplianceLogbookStatusService);
  private dialog = inject(MatDialog);
  private overlay = inject(Overlay);

  /** The period, "yyyy-MM-dd" both included; the status page sends only a valid one. */
  @Input({required: true}) from!: string;
  @Input({required: true}) to!: string;

  readonly adhocUrl = ADHOC_TASKS_URL;
  readonly entryTime = logbookEntryTime;
  /** A constant: a key with {{…}} cannot be written inside a template binding. */
  readonly photoLabelKey = 'Image {{index}}';

  logbooks: LogbookStatusRowModel[] = [];
  loaded = false;
  openTemplateId: number | null = null;
  entries: LogbookStatusEntryModel[] | null = null;
  /** The registrations whose answers are shown. */
  openEntries = new Set<number>();
  error: string | null = null;

  private listSub?: Subscription;
  private entriesSub?: Subscription;

  ngOnChanges(): void {
    this.closeEntries();
    this.error = null;
    this.logbooks = [];
    this.loaded = false;
    this.listSub?.unsubscribe();
    this.listSub = this.service.getLogbooks(this.from, this.to).pipe(requireAnswer()).subscribe({
      next: result => {
        if (!result?.success) {
          this.fail(result);
          return;
        }
        this.logbooks = result.model ?? [];
        this.loaded = true;
      },
      error: e => this.fail(e),
    });
  }

  ngOnDestroy(): void {
    this.listSub?.unsubscribe();
    this.entriesSub?.unsubscribe();
  }

  toggle(logbook: LogbookStatusRowModel): void {
    if (this.openTemplateId === logbook.templateId) {
      this.closeEntries();
      return;
    }
    this.closeEntries();
    this.openTemplateId = logbook.templateId;
    this.entriesSub = this.service.getEntries(logbook.templateId, this.from, this.to).pipe(requireAnswer()).subscribe({
      next: result => {
        if (!result?.success) {
          this.fail(result);
          return;
        }
        this.entries = result.model ?? [];
      },
      error: e => this.fail(e),
    });
  }

  toggleEntry(entryId: number): void {
    if (!this.openEntries.delete(entryId)) {
      this.openEntries.add(entryId);
    }
  }

  isOpenFollowUp(entry: LogbookStatusEntryModel, taskId: number): boolean {
    return entry.openFollowUpTaskIds.includes(taskId);
  }

  /** The entry's free photos that have a stored file; null when there is none. */
  shownPhotos(entry: LogbookStatusEntryModel): LogbookEntryPhotoModel[] | null {
    const photos = (entry.photos ?? []).filter(photo => photo.fileName);
    return photos.length ? photos : null;
  }

  imageUrl(fileName: string | null): string {
    return `/api/template-files/get-image/${fileName}`;
  }

  /** The shared image lightbox on the entry's free photos, at the one clicked. */
  openPhotos(entry: LogbookStatusEntryModel, index: number): void {
    const photos = this.shownPhotos(entry) ?? [];
    this.dialog.open(CalendarImageLightboxComponent, {
      ...dialogConfigHelper(this.overlay, {
        images: photos.map(photo => photo.fileName!),
        thumbnails: photos.map(photo => photo.thumbnailFileName),
        startIndex: index,
      } as CalendarImageLightboxData),
      disableClose: false,
      maxWidth: '95vw',
      panelClass: 'calendar-lightbox-panel',
    });
  }

  private closeEntries(): void {
    this.entriesSub?.unsubscribe();
    this.openTemplateId = null;
    this.entries = null;
    this.openEntries = new Set();
  }

  private fail(error: unknown): void {
    this.error = complianceErrorMessage(error) ?? LOGBOOK_STATUS_LOAD_ERROR;
  }
}
