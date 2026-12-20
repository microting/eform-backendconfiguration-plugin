import {Component, DestroyRef, OnInit, inject, signal} from '@angular/core';
import {takeUntilDestroyed} from '@angular/core/rxjs-interop';
import {ActivatedRoute, Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Subject, catchError, finalize, map, of, switchMap} from 'rxjs';
import {SharedCalendarViewComponent} from '../../../../public/shared-calendar/components/shared-calendar-view/shared-calendar-view.component';
import {SharedCalendarModel, SharedCalendarRange} from '../../../../public/shared-calendar/shared-calendar.models';
import {ComplianceSharedCalendarsService} from '../../services/compliance-shared-calendars.service';
import {ComplianceSharedCalendarLinkBarComponent} from '../shared-calendar-link-bar/shared-calendar-link-bar.component';
import {complianceErrorText} from '../../services/compliance-errors';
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
 * property id that is not a positive number shows the load error. The link bar above the calendar shares it.
 */
@Component({
  selector: 'app-compliance-shared-calendar-viewer',
  imports: [TranslatePipe, SharedCalendarViewComponent, ComplianceSharedCalendarLinkBarComponent],
  templateUrl: './shared-calendar-viewer.component.html',
})
export class ComplianceSharedCalendarViewerComponent implements OnInit {
  private service = inject(ComplianceSharedCalendarsService);
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private destroyRef = inject(DestroyRef);

  readonly today = new Date();
  readonly calendar = signal<SharedCalendarModel | null>(null);
  readonly error = signal<string | null>(null);
  readonly loading = signal(false);

  /** The route's property id; null when it is not a positive number. */
  readonly propertyId = signal<number | null>(null);
  private ranges = new Subject<{propertyId: number; range: SharedCalendarRange}>();

  ngOnInit(): void {
    this.route.paramMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(params => {
      const id = Number(params.get('propertyId'));
      this.propertyId.set(Number.isInteger(id) && id > 0 ? id : null);
      if (this.propertyId() == null) {
        this.calendar.set(null);
        this.error.set(SHARED_CALENDAR_LOAD_ERROR);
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
    const propertyId = this.propertyId();
    if (propertyId != null) {
      this.ranges.next({propertyId, range});
    }
  }

  back(): void {
    this.router.navigate([`${COMPLIANCE_MODULE_URL}/calendar`]);
  }
}
