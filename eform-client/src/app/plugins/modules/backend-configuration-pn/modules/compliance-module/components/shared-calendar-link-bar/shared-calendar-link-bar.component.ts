import {Component, DOCUMENT, DestroyRef, OnInit, inject, signal} from '@angular/core';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {takeUntilDestroyed} from '@angular/core/rxjs-interop';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {format} from 'date-fns';
import {Observable, finalize} from 'rxjs';
import {OperationResult} from 'src/app/common/models';
import {SharedCalendarLinkModel} from '../../../../public/shared-calendar/shared-calendar.models';
import {ComplianceSharedCalendarsService} from '../../services/compliance-shared-calendars.service';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {COMPLIANCE_GENERIC_ERROR} from '../../services/compliance-templates.service';

export const SHARED_CALENDAR_LINK_LOAD_ERROR = 'Compliance module: The link could not be loaded';
export const SHARED_CALENDAR_LINK_COPY_ERROR = 'Compliance module: The link could not be copied';

export interface SharedCalendarLinkDialogData {
  propertyId: number;
  propertyName: string | null;
}

/** How long "Kopieret" shows before the button reads "Kopiér link" again. */
const COPIED_MS = 3000;

/** The public page's address: the code after #, so no server, proxy or access log ever sees it (spec section 5). */
export function sharedCalendarUrl(origin: string, code: string): string {
  return `${origin}/p/kalender#${code}`;
}

/**
 * The share overlay of "Vis kalender" (Skallen's, opened from the viewer's "Del med link"): "Del med link" with an
 * optional "Slutdato" while the property has no live link, else the URL read-only with its end date, "Kopiér link",
 * "Nyt link" (keeps the end date) and "Stop link" after a confirm, and "Luk". A link past its end date reads as no
 * link. The property's link comes from the tab's rows (there is no single-link GET). Every refusal shows the server's
 * reason (complianceErrorText).
 */
@Component({
  selector: 'app-compliance-shared-calendar-link-bar',
  imports: [MatDialogTitle, MatDialogContent, MatDialogActions, MatIcon, TranslatePipe],
  templateUrl: './shared-calendar-link-bar.component.html',
})
export class ComplianceSharedCalendarLinkBarComponent implements OnInit {
  private service = inject(ComplianceSharedCalendarsService);
  private document = inject(DOCUMENT);
  private translate = inject(TranslateService);
  private destroyRef = inject(DestroyRef);

  private dialogRef = inject<MatDialogRef<ComplianceSharedCalendarLinkBarComponent>>(MatDialogRef);
  readonly data = inject<SharedCalendarLinkDialogData>(MAT_DIALOG_DATA);

  /** The earliest "Slutdato" the server takes: today. */
  readonly todayKey = format(new Date(), 'yyyy-MM-dd');
  /** The live link; null while there is none. */
  readonly link = signal<SharedCalendarLinkModel | null>(null);
  /** The buttons show once the property's link is known. */
  readonly loaded = signal(false);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly confirmingStop = signal(false);
  readonly copied = signal(false);

  private copiedTimer: ReturnType<typeof setTimeout> | undefined;

  constructor() {
    this.destroyRef.onDestroy(() => clearTimeout(this.copiedTimer));
  }

  ngOnInit(): void {
    const propertyId = this.data.propertyId;
    this.run(this.service.getSharedCalendars(), result => {
      this.setLink(result.model?.find(row => row.propertyId === propertyId)?.link ?? null);
      this.loaded.set(true);
    }, SHARED_CALENDAR_LINK_LOAD_ERROR);
  }

  /** "Luk": closes the overlay; the viewer stays. */
  close(): void {
    this.dialogRef.close();
  }

  url(link: SharedCalendarLinkModel): string {
    return sharedCalendarUrl(this.document.location.origin, link.code);
  }

  /** "31. dec. 2026" in the current language, Danish when the runtime does not know it. */
  expiryText(value: string): string {
    const [y, m, d] = value.split('-').map(Number);
    const locales = [this.translate.getCurrentLang(), 'da'].filter((x): x is string => !!x);
    return new Intl.DateTimeFormat(locales, {day: 'numeric', month: 'short', year: 'numeric'})
      .format(new Date(y, m - 1, d));
  }

  /** "Del med link" (an empty "Slutdato" is null: no expiry) and "Nyt link": a new code; the old one stops. */
  create(expiresAt: string | null): void {
    this.confirmingStop.set(false);
    this.run(this.service.createLink(this.data.propertyId, {expiresAt}), result => this.setLink(result.model ?? null));
  }

  stop(): void {
    this.run(this.service.withdrawLink(this.data.propertyId), () => this.setLink(null));
  }

  copy(link: SharedCalendarLinkModel): void {
    this.resetCopied();
    this.error.set(null);
    // Undefined outside a secure context (plain http): say so instead of throwing.
    if (!navigator.clipboard) {
      this.error.set(SHARED_CALENDAR_LINK_COPY_ERROR);
      return;
    }
    navigator.clipboard.writeText(this.url(link)).then(
      () => {
        this.copied.set(true);
        this.copiedTimer = setTimeout(() => this.copied.set(false), COPIED_MS);
      },
      () => this.error.set(SHARED_CALENDAR_LINK_COPY_ERROR),
    );
  }

  /** A link past its last day no longer works: it reads as none, so "Del med link" makes a new one. */
  private setLink(link: SharedCalendarLinkModel | null): void {
    this.link.set(link && (link.expiresAt == null || link.expiresAt >= this.todayKey) ? link : null);
    this.confirmingStop.set(false);
    this.resetCopied();
  }

  private resetCopied(): void {
    clearTimeout(this.copiedTimer);
    this.copied.set(false);
  }

  /** One call at a time; a refusal (success false, completing empty or an error) shows the server's reason. */
  private run<T extends OperationResult>(call: Observable<T>, done: (result: T) => void,
    fallback = COMPLIANCE_GENERIC_ERROR): void {
    this.busy.set(true);
    this.error.set(null);
    this.resetCopied();
    call.pipe(
      requireSuccess<T>(),
      finalize(() => this.busy.set(false)),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({next: done, error: e => this.error.set(complianceErrorText(e, fallback))});
  }
}
