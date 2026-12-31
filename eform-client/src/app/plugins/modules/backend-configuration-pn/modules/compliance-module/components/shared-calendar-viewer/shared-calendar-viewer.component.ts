import {Component, DestroyRef, OnInit, inject, signal} from '@angular/core';
import {takeUntilDestroyed} from '@angular/core/rxjs-interop';
import {ActivatedRoute, Router} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {Subject, catchError, finalize, map, of, switchMap} from 'rxjs';
import {SharedCalendarViewComponent} from '../../../../public/shared-calendar/components/shared-calendar-view/shared-calendar-view.component';
import {SharedCalendarModel, SharedCalendarRange, SharedCalendarRowModel} from '../../../../public/shared-calendar/shared-calendar.models';
import {ComplianceSharedCalendarsService} from '../../services/compliance-shared-calendars.service';
import {ComplianceSharedCalendarSetsPanelComponent} from '../shared-calendar-sets-panel/shared-calendar-sets-panel.component';
import {ComplianceSharedCalendarLinkBarComponent, SharedCalendarLinkDialogData} from '../shared-calendar-link-bar/shared-calendar-link-bar.component';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {SHARED_CALENDARS_LOAD_ERROR} from '../shared-calendars-page/shared-calendars-page.component';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';

export const SHARED_CALENDAR_LOAD_ERROR = 'Compliance module: The calendar could not be loaded';

/** The view's outcome of one load. */
interface Loaded {
  calendar: SharedCalendarModel | null;
  error: string | null;
}

function failure(e: unknown): Loaded {
  return {calendar: null, error: complianceErrorText(e, SHARED_CALENDAR_LOAD_ERROR)};
}

/**
 * "Vis kalender": a property's shared calendar as everyone with the link sees it, full screen, fed by the admin
 * endpoint in the admin's language. The view asks for each range it shows; a newer range cancels an older load. A
 * property id that is not a positive number shows the load error. "Del med link" opens the share overlay.
 */
@Component({
  selector: 'app-compliance-shared-calendar-viewer',
  imports: [MatIcon, TranslatePipe, SharedCalendarViewComponent, ComplianceSharedCalendarSetsPanelComponent],
  templateUrl: './shared-calendar-viewer.component.html',
})
export class ComplianceSharedCalendarViewerComponent implements OnInit {
  private service = inject(ComplianceSharedCalendarsService);
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private destroyRef = inject(DestroyRef);
  private dialog = inject(MatDialog);

  readonly today = new Date();
  readonly calendar = signal<SharedCalendarModel | null>(null);
  readonly error = signal<string | null>(null);
  readonly loading = signal(false);

  /** The route's property id; null when it is not a positive number. */
  readonly propertyId = signal<number | null>(null);
  /** The property's tab row (its sets and the ones shown); null until loaded. */
  readonly row = signal<SharedCalendarRowModel | null>(null);
  readonly settingUp = signal(false);
  readonly rowError = signal<string | null>(null);
  private lastRange: SharedCalendarRange | null = null;
  private ranges = new Subject<{propertyId: number; range: SharedCalendarRange}>();

  ngOnInit(): void {
    this.route.paramMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(params => {
      const id = Number(params.get('propertyId'));
      this.propertyId.set(Number.isInteger(id) && id > 0 ? id : null);
      if (this.propertyId() == null) {
        this.calendar.set(null);
        this.error.set(SHARED_CALENDAR_LOAD_ERROR);
      } else {
        this.loadRow(id);
      }
    });
    this.ranges.pipe(
      switchMap(({propertyId, range}) => {
        this.loading.set(true);
        return this.service.getSharedCalendar(propertyId, range).pipe(
          map((result): Loaded => result?.success ? {calendar: result.model ?? null, error: null} : failure(result)),
          catchError(e => of(failure(e))),
          finalize(() => this.loading.set(false)),
        );
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(({calendar, error}) => {
      this.calendar.set(calendar);
      this.error.set(error);
    });
  }

  onRangeChange(range: SharedCalendarRange): void {
    this.lastRange = range;
    this.reload();
  }

  /** The saved choice changes what the calendar holds: the row follows and the range on screen is loaded again. */
  onSetsSaved(shownSetIds: number[]): void {
    const row = this.row();
    if (row) {
      row.shownSetIds = shownSetIds;
    }
    this.reload();
  }

  /** "Del med link": the share overlay (link, Kopiér link, Nyt link, Stop link, Slutdato, Luk) over the calendar. */
  openShare(): void {
    const propertyId = this.propertyId();
    if (propertyId == null) {
      return;
    }
    const data: SharedCalendarLinkDialogData = {propertyId, propertyName: this.row()?.propertyName ?? null};
    this.dialog.open(ComplianceSharedCalendarLinkBarComponent, {data, width: '720px', maxWidth: '95vw'});
  }

  back(): void {
    this.router.navigate([`${COMPLIANCE_MODULE_URL}/calendar`]);
  }

  private reload(): void {
    const propertyId = this.propertyId();
    if (propertyId != null && this.lastRange) {
      this.ranges.next({propertyId, range: this.lastRange});
    }
  }

  /** The panel needs the property's sets from the tab's rows (there is no single-row GET). */
  private loadRow(propertyId: number): void {
    this.row.set(null);
    this.rowError.set(null);
    this.service.getSharedCalendars().pipe(requireSuccess(), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => this.row.set(result.model?.find(r => r.propertyId === propertyId) ?? null),
      error: e => this.rowError.set(complianceErrorText(e, SHARED_CALENDARS_LOAD_ERROR)),
    });
  }
}
