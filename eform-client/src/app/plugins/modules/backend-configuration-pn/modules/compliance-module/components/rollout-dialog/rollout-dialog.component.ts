import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, forkJoin, of} from 'rxjs';
import {map, switchMap, tap} from 'rxjs/operators';
import {CommonDictionaryModel} from 'src/app/common/models';
import {
  BackendConfigurationPnPropertiesService,
  BackendConfigurationPnWorkerTagsService,
  WorkerTagModel,
} from '../../../../services';
import {
  ControlPreviewRowModel,
  ControlRolloutListItemModel,
  ControlRolloutModel,
  ControlRolloutRunModel,
  localDateString,
  nextMonday,
  rolloutStartDate,
} from '../../models/compliance-rollouts.models';
import {ComplianceRolloutsService} from '../../services/compliance-rollouts.service';
import {complianceErrorText} from '../../services/compliance-errors';
import {ComplianceRolloutPreviewComponent} from '../rollout-preview/rollout-preview.component';
import {ComplianceRolloutRunProgressComponent} from '../rollout-run-progress/rollout-run-progress.component';

export interface RolloutDialogData {
  setId: number;
  setName: string;
}

export const START_DATE_IN_PAST =
  'Compliance module: The start date must not be before today';

const DEFAULT_START_HOUR = 7;
const DEFAULT_DURATION = 1;

/** "Klokkeslæt": 00:00 to 23:30 in half hours (the server takes 0 to 23.5). */
export const START_HOURS = Array.from({length: 48}, (_, i) => i / 2);
/** "Varighed" in hours. */
export const DURATIONS = [0.5, 1, 1.5, 2, 3, 4, 6, 8];

export function hourLabel(hour: number): string {
  const minutes = Math.round(hour * 60);
  return `${String(Math.floor(minutes / 60)).padStart(2, '0')}:${String(minutes % 60).padStart(2, '0')}`;
}

/**
 * "Udrul til ejendomme": a set's rollout (a new one, or one this set already has) with its properties, start date
 * (next Monday by default, never before today), worker group, and hour and length in the calendar. A group may only
 * be chosen where it has live members: every property where it has none is marked, and "Forhåndsvisning" and "Kør"
 * wait until each gets another group or is removed (the server checks again). "Forhåndsvisning" saves the rollout
 * and shows what a run would do; "Kør" saves it, starts a run and shows its progress.
 */
@Component({
  selector: 'app-compliance-rollout-dialog',
  imports: [
    FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe,
    ComplianceRolloutPreviewComponent, ComplianceRolloutRunProgressComponent,
  ],
  templateUrl: './rollout-dialog.component.html',
})
export class ComplianceRolloutDialogComponent implements OnInit {
  readonly data = inject<RolloutDialogData>(MAT_DIALOG_DATA);
  private dialogRef = inject(MatDialogRef<ComplianceRolloutDialogComponent>);
  private service = inject(ComplianceRolloutsService);
  private propertiesService = inject(BackendConfigurationPnPropertiesService);
  private workerTagsService = inject(BackendConfigurationPnWorkerTagsService);

  readonly startHours = START_HOURS.map(value => ({value, label: hourLabel(value)}));
  readonly durations = DURATIONS;
  readonly hourLabel = hourLabel;
  readonly startDateError = START_DATE_IN_PAST;

  step: 'form' | 'preview' | 'run' = 'form';
  properties: CommonDictionaryModel[] = [];
  groups: WorkerTagModel[] = [];
  /** This set's rollouts. */
  rollouts: ControlRolloutListItemModel[] = [];

  rolloutId = 0;
  name = '';
  startDate = '';
  workerTagId: number | null = null;
  startHour = DEFAULT_START_HOUR;
  duration = DEFAULT_DURATION;
  selected = new Set<number>();
  /** A property's own group; absent uses the rollout's. */
  overrides = new Map<number, number>();
  /** The selected properties where the effective group has no live member, as the server last answered. */
  withoutMembers = new Set<number>();

  previewRows: ControlPreviewRowModel[] = [];
  run: ControlRolloutRunModel | null = null;
  busy = false;
  /** A group check is on its way: Forhåndsvisning and Kør wait for it. */
  checking = false;
  /** A run is in progress: the dialog does not close. */
  running = false;
  error: string | null = null;

  /** Only the answer of the latest group check counts. */
  private checkRequest = 0;

  ngOnInit(): void {
    this.resetToNew();
    forkJoin([
      this.propertiesService.getAllPropertiesDictionary(),
      this.workerTagsService.getWorkerTags(),
      this.service.getRollouts(),
    ]).subscribe(([properties, groups, rollouts]) => {
      this.properties = properties?.success ? properties.model ?? [] : [];
      this.groups = groups?.success ? groups.model ?? [] : [];
      this.rollouts = rollouts?.success
        ? (rollouts.model ?? []).filter(r => r.controlSetId === this.data.setId)
        : [];
      if (this.rollouts.length) {
        this.openRollout(this.rollouts[0].id);
      }
    });
  }

  /** Today as "yyyy-MM-dd" in the user's own time zone. */
  get today(): string {
    return localDateString(new Date());
  }

  get startDateInPast(): boolean {
    return !this.startDate || this.startDate < this.today;
  }

  get selectedProperties(): CommonDictionaryModel[] {
    return this.properties.filter(p => this.selected.has(p.id));
  }

  /** True while "Forhåndsvisning" and "Kør" must wait. */
  get blocked(): boolean {
    return this.busy || this.checking || this.startDateInPast || this.workerTagId === null || !this.name.trim() ||
      this.selected.size === 0 || this.selectedProperties.some(p => this.withoutMembers.has(p.id));
  }

  groupOf(propertyId: number): number | null {
    return this.overrides.get(propertyId) ?? this.workerTagId;
  }

  onRolloutChosen(id: number): void {
    if (id) {
      this.openRollout(id);
    } else {
      this.resetToNew();
    }
  }

  /** A new rollout of the set: its name, next Monday, no properties. Group, hour and length are kept. */
  private resetToNew(): void {
    this.rolloutId = 0;
    this.name = this.data.setName;
    this.startDate = this.defaultStartDate();
    this.selected = new Set();
    this.overrides = new Map();
    this.withoutMembers = new Set();
  }

  private defaultStartDate(): string {
    return localDateString(nextMonday(new Date()));
  }

  private openRollout(id: number): void {
    this.service.getRollout(id).subscribe(result => {
      const rollout = result?.model;
      if (!result?.success || !rollout) {
        return;
      }
      this.rolloutId = rollout.id;
      this.name = rollout.name;
      const stored = rolloutStartDate(rollout.defaultStartDate);
      // A rollout that started in the past is run again from next Monday unless the user picks another day.
      this.startDate = stored && stored >= this.today ? stored : this.defaultStartDate();
      this.workerTagId = rollout.defaultWorkerTagId || null;
      this.startHour = rollout.startHour;
      this.duration = rollout.duration;
      this.selected = new Set(rollout.properties.map(p => p.propertyId));
      this.overrides = new Map(rollout.properties.filter(p => p.workerTagId != null)
        .map(p => [p.propertyId, p.workerTagId!]));
      this.withoutMembers = new Set(rollout.properties.filter(p => !p.groupHasMembers).map(p => p.propertyId));
      this.checkGroups();
    });
  }

  toggleProperty(propertyId: number, checked: boolean): void {
    if (checked) {
      this.selected.add(propertyId);
    } else {
      this.removeProperty(propertyId);
    }
    this.checkGroups();
  }

  private removeProperty(propertyId: number): void {
    this.selected.delete(propertyId);
    this.overrides.delete(propertyId);
    this.withoutMembers.delete(propertyId);
  }

  onGroupChange(workerTagId: number | null): void {
    this.workerTagId = workerTagId;
    this.checkGroups();
  }

  onPropertyGroupChange(propertyId: number, workerTagId: number | null): void {
    if (workerTagId === null || workerTagId === this.workerTagId) {
      this.overrides.delete(propertyId);
    } else {
      this.overrides.set(propertyId, workerTagId);
    }
    this.checkGroups();
  }

  /**
   * Asks the server, per group, which of the selected properties it has no live member on. Only the latest check
   * counts, so a late answer for a group or selection that changed meanwhile is dropped.
   */
  checkGroups(): void {
    const byGroup = new Map<number, number[]>();
    for (const propertyId of this.selected) {
      const group = this.groupOf(propertyId);
      if (group !== null) {
        byGroup.set(group, [...(byGroup.get(group) ?? []), propertyId]);
      }
    }
    const request = ++this.checkRequest;
    if (!byGroup.size) {
      this.checking = false;
      this.withoutMembers = new Set();
      return;
    }
    this.checking = true;
    const checks: Observable<number[]>[] = [...byGroup].map(([group, ids]) =>
      this.service.checkGroup(group, ids).pipe(map(result => result?.success ? result.model ?? [] : [])));
    forkJoin(checks).subscribe({
      next: answers => {
        if (request === this.checkRequest) {
          this.withoutMembers = new Set(answers.flat());
        }
      },
      complete: () => this.endCheck(request),
      error: () => this.endCheck(request),
    });
  }

  private endCheck(request: number): void {
    if (request === this.checkRequest) {
      this.checking = false;
    }
  }

  private toModel(): ControlRolloutModel {
    return {
      id: this.rolloutId,
      controlSetId: this.data.setId,
      name: this.name.trim(),
      defaultStartDate: this.startDate,
      defaultWorkerTagId: this.workerTagId!,
      startHour: this.startHour,
      duration: this.duration,
      properties: this.selectedProperties.map(p => ({
        propertyId: p.id, propertyName: p.name, workerTagId: this.overrides.get(p.id) ?? null, groupHasMembers: true,
      })),
    };
  }

  /** Creates or updates the rollout; emits its id, or null when the server refused. */
  private save(): Observable<number | null> {
    const model = this.toModel();
    const saved: Observable<number | null> = model.id
      ? this.service.updateRollout(model).pipe(map(result => result?.success ? model.id : null))
      : this.service.createRollout(model).pipe(map(result => result?.success ? result.model || null : null));
    return saved.pipe(tap(id => {
      if (id) {
        this.rolloutId = id;
      }
    }));
  }

  /**
   * Takes the rollout's id (null when its save was refused), then makes the call with it. A refused save or call
   * shows the server's reason; onResult gets the model of a successful call.
   */
  private saveThen<T>(rolloutId: Observable<number | null>,
                      call: (id: number) => Observable<{success: boolean; model?: T} | null>,
                      onResult: (model: T | undefined) => void): void {
    this.busy = true;
    this.error = null;
    rolloutId.pipe(
      switchMap(id => id === null
        ? of({refusal: undefined as unknown})
        : call(id).pipe(map(result => result?.success ? {model: result.model} : {refusal: result as unknown}))),
    ).subscribe({
      next: answer => {
        this.busy = false;
        if ('refusal' in answer) {
          this.error = complianceErrorText(answer.refusal);
        } else {
          onResult(answer.model);
        }
      },
      error: e => this.fail(e),
    });
  }

  showPreview(): void {
    if (this.blocked) {
      return;
    }
    this.saveThen(this.save(), id => this.service.preview(id), rows => {
      this.previewRows = rows ?? [];
      this.step = 'preview';
    });
  }

  startRun(): void {
    if (this.step === 'form' ? this.blocked : this.busy) {
      return;
    }
    const rolloutId = this.step === 'preview' ? of(this.rolloutId) : this.save();
    this.saveThen(rolloutId, id => this.service.startRun(id), run => {
      if (run) {
        this.run = run;
        this.step = 'run';
      } else {
        this.error = complianceErrorText(undefined);
      }
    });
  }

  back(): void {
    this.step = 'form';
    this.error = null;
  }

  /** While a run goes on the dialog stays open: closing it would stop the run between two properties. */
  onRunningChange(running: boolean): void {
    this.running = running;
    this.dialogRef.disableClose = running;
  }

  close(): void {
    if (!this.running) {
      this.dialogRef.close(this.rolloutId || null);
    }
  }

  private fail(error: unknown): void {
    this.busy = false;
    this.error = complianceErrorText(error);
  }
}
