import {Component, InjectionToken, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {BackendConfigurationPnWorkerTagsService, WorkerTagModel} from '../../../../services';
import {ControlPlanningRowModel} from '../../models/compliance-planning.models';
import {serverDate} from '../../models/compliance-rollouts.models';

export interface StartDialogData {
  /** "start": a start date and a group; "resume": only the notice that dates in the pause come back overdue. */
  mode: 'start' | 'resume';
  propertyId: number;
  rows: ControlPlanningRowModel[];
}

/** What "Start" closes with; "Genoptag" closes with true. */
export interface StartDialogResult {
  /** The user's local date, "yyyy-MM-dd" (never toISOString of local midnight, which is the day before in Denmark). */
  startDate: string;
  workerTagId: number;
}

/** The clock the dialog reads "today" from (a spec pins it). */
export const COMPLIANCE_NOW = new InjectionToken<() => Date>('COMPLIANCE_NOW', {
  providedIn: 'root',
  factory: () => () => new Date(),
});

/** A date as the user's calendar shows it: "yyyy-MM-dd". */
export function localIsoDate(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

/**
 * "Start valgte" and "Genoptag". Start asks for a start date (today or later) and a group; only groups with live
 * members on the property are offered (the server checks again). Resume says that dates in the pause come back overdue.
 */
@Component({
  selector: 'app-compliance-start-dialog',
  imports: [FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './start-dialog.component.html',
})
export class ComplianceStartDialogComponent implements OnInit {
  private dialogRef = inject<MatDialogRef<ComplianceStartDialogComponent, StartDialogResult | true>>(MatDialogRef);
  private workerTagsService = inject(BackendConfigurationPnWorkerTagsService);
  readonly data = inject<StartDialogData>(MAT_DIALOG_DATA);

  readonly today = localIsoDate(inject(COMPLIANCE_NOW)());
  startDate = this.initialStartDate();
  workerTagId: number | null = null;
  groups: WorkerTagModel[] = [];
  groupsLoaded = false;

  ngOnInit(): void {
    if (this.data.mode !== 'start') {
      return;
    }
    this.workerTagsService.getWorkerTags(this.data.propertyId).subscribe(result => {
      this.groups = result?.success
        ? (result.model ?? []).filter(group => (group.memberSiteIds?.length ?? 0) > 0)
        : [];
      this.groupsLoaded = true;
      const current = new Set(this.data.rows.map(row => row.workerTagId));
      this.workerTagId = current.size === 1 && this.groups.some(group => current.has(group.id))
        ? [...current][0]
        : null;
    });
  }

  get dateInPast(): boolean {
    return !!this.startDate && this.startDate < this.today;
  }

  get canConfirm(): boolean {
    return this.data.mode === 'resume' || (!!this.startDate && !this.dateInPast && this.workerTagId != null);
  }

  confirm(): void {
    if (!this.canConfirm) {
      return;
    }
    this.dialogRef.close(this.data.mode === 'resume'
      ? true
      : {startDate: this.startDate, workerTagId: this.workerTagId!});
  }

  cancel(): void {
    this.dialogRef.close();
  }

  /** The rows' own start date when they share one that has not passed, else today. */
  private initialStartDate(): string {
    const dates = new Set(this.data.rows.map(row => serverDate(row.startDate)));
    const [only] = dates;
    return dates.size === 1 && only && only >= this.today ? only : this.today;
  }
}
