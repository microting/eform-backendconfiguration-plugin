import {Component, OnInit, inject} from '@angular/core';
import {MatCard} from '@angular/material/card';
import {Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {finalize} from 'rxjs';
import {
  SharedCalendarRowModel,
  SharedCalendarSetCountModel,
} from '../../../../public/shared-calendar/shared-calendar.models';
import {ComplianceSharedCalendarsService} from '../../services/compliance-shared-calendars.service';
import {complianceErrorText} from '../../services/compliance-errors';
import {COMPLIANCE_MODULE_URL, ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';
import {
  ComplianceSharedCalendarSetsPanelComponent,
  sharedCalendarSetNames,
} from '../shared-calendar-sets-panel/shared-calendar-sets-panel.component';

export const SHARED_CALENDARS_LOAD_ERROR = 'Compliance module: The calendars could not be loaded';

/**
 * "Kalender": each property with a control link, its sets with running controls and the sets its shared calendar
 * shows, in the server's order (the locked Microting set, Miljøtilsyn, first). "Vis kalender" opens the property's
 * calendar (calendar/:propertyId).
 */
@Component({
  selector: 'app-compliance-shared-calendars-page',
  imports: [
    MatCard, TranslatePipe, ComplianceModuleTabsComponent, CompliancePageTitleComponent,
    ComplianceSharedCalendarSetsPanelComponent,
  ],
  templateUrl: './shared-calendars-page.component.html',
})
export class ComplianceSharedCalendarsPageComponent implements OnInit {
  private service = inject(ComplianceSharedCalendarsService);
  private router = inject(Router);

  rows: SharedCalendarRowModel[] = [];
  loaded = false;
  error: string | null = null;
  /** The property whose "Opsæt kalender" panel is open under its row. */
  settingUpId: number | null = null;

  ngOnInit(): void {
    this.service.getSharedCalendars().pipe(finalize(() => this.loaded = true)).subscribe({
      next: result => {
        if (result?.success) {
          this.rows = result.model ?? [];
        } else {
          this.fail(result);
        }
      },
      error: e => this.fail(e),
    });
  }

  /** The sets with at least one running control. */
  runningSets(row: SharedCalendarRowModel): SharedCalendarSetCountModel[] {
    return row.sets.filter(s => s.runningCount > 0);
  }

  /** The names of the sets the calendar shows, in the answer's order. */
  shownSets(row: SharedCalendarRowModel): string[] {
    return sharedCalendarSetNames(row, row.shownSetIds);
  }

  openCalendar(row: SharedCalendarRowModel): void {
    this.router.navigate([`${COMPLIANCE_MODULE_URL}/calendar`, row.propertyId]);
  }

  toggleSetUp(row: SharedCalendarRowModel): void {
    this.settingUpId = this.settingUpId === row.propertyId ? null : row.propertyId;
  }

  /** The saved choice is what the row shows from now on. */
  onSetsSaved(row: SharedCalendarRowModel, shownSetIds: number[]): void {
    row.shownSetIds = shownSetIds;
  }

  private fail(e: unknown): void {
    this.error = complianceErrorText(e, SHARED_CALENDARS_LOAD_ERROR);
  }
}
