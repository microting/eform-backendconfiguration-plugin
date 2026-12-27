import {Component, Input, OnChanges, OnDestroy, inject} from '@angular/core';
import {RouterLink} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Subscription} from 'rxjs';
import {LogbookStatusEntryModel, LogbookStatusRowModel} from '../../models/compliance-logbooks.models';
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
 * Status's logbook packs, below the sets: "Logbog · navn · udfyldes ved behov" with Ejendomme, Registreringer, Med
 * afvigelse and Åbne opf. for the period (a logbook has no due rounds, so no "Udført %"). A pack opens into one row
 * per registration (Nr., Dato kl., Ejendom, Oprettet af, Opfølgning, Status), and a row opens into its answers. A
 * follow-up links to Adhoc. Created by status-page only while logbooks are on, so nothing here is injected or
 * fetched for a tenant without them. A new period reloads the packs and closes them.
 */
@Component({
  selector: 'app-compliance-logbook-status-panel',
  imports: [RouterLink, TranslatePipe],
  templateUrl: './logbook-status-panel.component.html',
})
export class ComplianceLogbookStatusPanelComponent implements OnChanges, OnDestroy {
  private service = inject(ComplianceLogbookStatusService);

  /** The period, "yyyy-MM-dd" both included; the status page sends only a valid one. */
  @Input({required: true}) from!: string;
  @Input({required: true}) to!: string;

  readonly adhocUrl = ADHOC_TASKS_URL;
  readonly entryTime = logbookEntryTime;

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
    this.closePack();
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
      this.closePack();
      return;
    }
    this.closePack();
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

  private closePack(): void {
    this.entriesSub?.unsubscribe();
    this.openTemplateId = null;
    this.entries = null;
    this.openEntries = new Set();
  }

  private fail(error: unknown): void {
    this.error = complianceErrorMessage(error) ?? LOGBOOK_STATUS_LOAD_ERROR;
  }
}
