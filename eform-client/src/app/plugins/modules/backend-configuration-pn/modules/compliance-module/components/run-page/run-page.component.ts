import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIcon} from '@angular/material/icon';
import {ActivatedRoute, Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, forkJoin, of} from 'rxjs';
import {map, switchMap} from 'rxjs/operators';
import {PropertyOverviewRow} from '../../models/compliance-properties.models';
import {
  ControlRolloutModel,
  ControlRolloutPlanGroupModel,
  ControlRolloutPlanTaskModel,
  ControlRolloutRunModel,
  localDateString,
  serverDate,
} from '../../models/compliance-rollouts.models';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {complianceErrorText} from '../../services/compliance-errors';
import {CompliancePropertiesService} from '../../services/compliance-properties.service';
import {ComplianceRolloutsService} from '../../services/compliance-rollouts.service';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {ComplianceRolloutRunProgressComponent} from '../rollout-run-progress/rollout-run-progress.component';

/** Skallen's refusals of "Næste" and "Gem i Planlægning". */
export const RUN_TEXTS = {
  noProperty: 'Compliance run: Choose at least one property.',
  noDateNoGroup: 'Compliance run: Set a start date and a worker group on every task.',
  noDate: 'Compliance run: Set a start date on every task.',
  noGroup: 'Compliance run: Choose a worker group on every task.',
};

/** Kept for a new rollout (the one-step "Udrul" fields Klokkeslæt and Varighed left the UI, call 3). */
const NEW_START_HOUR = 7;
const NEW_DURATION = 1;

/** Step 1's search over name, address, CHR and owner (Skallen `koersel`). */
export function matchesSearch(row: PropertyOverviewRow, search: string): boolean {
  const q = search.trim().toLowerCase();
  return !q || [row.name, row.street, row.address, row.zipCode, row.city, row.chr, row.ownerName]
    .some(x => (x ?? '').toLowerCase().includes(q));
}

/** The line under a property's name in step 1: its address, when it has one. */
export function addressOf(row: PropertyOverviewRow): string {
  return row.address?.trim() || [row.street, row.city].filter(x => x?.trim()).join(', ');
}

/** "Gem i Planlægning" refuses missing dates or groups with one of Skallen's three texts; null when all are set. */
export function missingText(dates: (string | null)[], groups: (number | null)[]): string | null {
  const noDate = dates.some(x => !x);
  const noGroup = groups.some(x => x === null);
  if (noDate && noGroup) {
    return RUN_TEXTS.noDateNoGroup;
  }
  if (noDate) {
    return RUN_TEXTS.noDate;
  }
  return noGroup ? RUN_TEXTS.noGroup : null;
}

/** Step 1's sortable columns (Skallen `ksort`): the address column sorts by the property's name. */
export type PropertySortKey = 'name' | 'zipCode' | 'city' | 'chr' | 'ownerName';

/** The sorted copy of the properties: the text of the column, Danish and numeric, ties by name. */
export function sortProperties(rows: PropertyOverviewRow[], key: PropertySortKey, dir: 1 | -1): PropertyOverviewRow[] {
  const text = (r: PropertyOverviewRow) => r[key] ?? '';
  return [...rows].sort((a, b) =>
    dir * text(a).localeCompare(text(b), 'da', {numeric: true}) || a.name.localeCompare(b.name, 'da', {numeric: true}));
}

/** The two fields of a step 2 row the bulk rows fill and clear. */
type BulkField = 'startDate' | 'workerTagId';

/** One row of step 2. */
interface TaskRow {
  task: ControlRolloutPlanTaskModel;
  startDate: string;
  workerTagId: number | null;
}

/**
 * The run of an own control (E2, Skallen `koersel()`): step 1 "Vælg ejendomme" (search, sort, tick), step 2
 * "Planlæg" (a start date and a worker group per task; "Startdato på alle" and "Medarbejdergruppe på alle" fill the tasks that have none, "Nulstil" clears them; the buttons sit in the top bar), then "Gem i
 * Planlægning": the set's one rollout is created or updated with the plan per task, a run goes over every property,
 * and the page opens Planlægning. A rerun starts with the last run's properties and plan.
 */
@Component({
  selector: 'app-compliance-run-page',
  imports: [FormsModule, MatIcon, TranslatePipe, ComplianceRolloutRunProgressComponent],
  templateUrl: './run-page.component.html',
})
export class ComplianceRunPageComponent implements OnInit {
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private setsService = inject(ComplianceControlSetsService);
  private propertiesService = inject(CompliancePropertiesService);
  private service = inject(ComplianceRolloutsService);

  readonly addressOf = addressOf;

  /** Step 1's column heads, in Skallen's order. */
  readonly sortColumns: {key: PropertySortKey; label: string}[] = [
    {key: 'name', label: 'Compliance run: Address'},
    {key: 'zipCode', label: 'Compliance run: Postcode'},
    {key: 'city', label: 'Compliance run: Town'},
    {key: 'chr', label: 'CHR'},
    {key: 'ownerName', label: 'Compliance run: Owner'},
  ];

  setId = 0;
  setName = '';
  /** Microting's locked Miljøtilsyn is an eco leaf, an own control the dynamic_feed icon (as in Program). */
  setIcon = 'dynamic_feed';
  step: 1 | 2 | 3 = 1;
  loading = true;
  busy = false;
  error: string | null = null;

  /** The set's rollout run again (the newest), or null for its first run. */
  rollout: ControlRolloutModel | null = null;

  properties: PropertyOverviewRow[] = [];
  search = '';
  sortKey: PropertySortKey = 'name';
  sortDir: 1 | -1 = 1;
  selected = new Set<number>();

  rows: TaskRow[] = [];
  groups: ControlRolloutPlanGroupModel[] = [];
  /** The "på alle" fields of step 2. */
  bulkDate = '';
  bulkGroup: number | null = null;
  /** Set when "Gem i Planlægning" found a task without a date or group, to mark those fields. */
  showMissing = false;

  run: ControlRolloutRunModel | null = null;
  runFailed = false;

  ngOnInit(): void {
    this.setId = Number(this.route.snapshot.paramMap.get('setId'));
    forkJoin([
      this.setsService.getSet(this.setId),
      this.propertiesService.list({}),
      this.service.getRollouts(),
    ]).pipe(
      switchMap(([set, properties, rollouts]) => {
        this.setName = set?.model?.name ?? '';
        this.setIcon = set?.model?.isLocked ? 'eco' : 'dynamic_feed';
        this.properties = [...(properties?.success ? properties.model?.items ?? [] : [])]
          .sort((a, b) => a.name.localeCompare(b.name, 'da', {numeric: true}));
        const newest = (rollouts?.success ? rollouts.model ?? [] : [])
          .filter(r => r.controlSetId === this.setId)
          .sort((a, b) => b.id - a.id)[0];
        return newest ? this.service.getRollout(newest.id).pipe(map(r => r?.success ? r.model ?? null : null)) : of(null);
      }),
    ).subscribe({
      next: rollout => {
        this.rollout = rollout;
        // Call 7: a rerun starts with the properties of the last run ticked.
        const known = new Set(this.properties.map(p => p.id));
        this.selected = new Set((rollout?.properties ?? []).map(p => p.propertyId).filter(id => known.has(id)));
        this.loading = false;
      },
      error: e => this.fail(e),
    });
  }

  get today(): string {
    return localDateString(new Date());
  }

  /** Step 2's footer names this many of the chosen properties, then "og N mere". */
  readonly footerLimit = 5;

  /** "Ejendomme: …" under step 2: the first chosen properties, in list order. */
  get selectedNames(): string {
    return this.properties.filter(p => this.selected.has(p.id)).slice(0, this.footerLimit).map(p => p.name).join(' · ');
  }

  get isRerun(): boolean {
    return (this.rollout?.runCount ?? 0) > 0;
  }

  get visible(): PropertyOverviewRow[] {
    return sortProperties(this.properties.filter(p => matchesSearch(p, this.search)), this.sortKey, this.sortDir);
  }

  get allVisibleSelected(): boolean {
    const visible = this.visible;
    return visible.length > 0 && visible.every(p => this.selected.has(p.id));
  }

  get someVisibleSelected(): boolean {
    return !this.allVisibleSelected && this.visible.some(p => this.selected.has(p.id));
  }

  toggle(id: number, checked: boolean): void {
    if (checked) {
      this.selected.add(id);
    } else {
      this.selected.delete(id);
    }
    this.error = null;
  }

  /** The header box: ticks every shown property, or clears them when all are ticked. */
  selectVisible(checked: boolean): void {
    this.visible.forEach(p => this.toggle(p.id, checked));
  }

  /** "Fravælg alle": every property cleared, shown or not (Skallen `kingen`; "Vælg alle viste" is `selectVisible(true)`). */
  selectNone(): void {
    this.selected.clear();
    this.error = null;
  }

  /** A click on a column head sorts by it; a second click turns the direction. */
  sortBy(key: PropertySortKey): void {
    if (this.sortKey === key) {
      this.sortDir = this.sortDir === 1 ? -1 : 1;
    } else {
      this.sortKey = key;
      this.sortDir = 1;
    }
  }

  ariaSort(key: PropertySortKey): 'ascending' | 'descending' | null {
    if (this.sortKey !== key) {
      return null;
    }
    return this.sortDir === 1 ? 'ascending' : 'descending';
  }

  /** The arrow of the column sorted by; null for the others. */
  sortIcon(key: PropertySortKey): string | null {
    if (this.sortKey !== key) {
      return null;
    }
    return this.sortDir === 1 ? 'arrow_upward' : 'arrow_downward';
  }

  /** "Næste": the plan's tasks and the groups on the chosen properties. */
  next(): void {
    if (!this.selected.size) {
      this.error = RUN_TEXTS.noProperty;
      return;
    }
    this.busy = true;
    this.error = null;
    this.service.plan({controlSetId: this.setId, rolloutId: this.rollout?.id ?? 0, propertyIds: this.selectedIds})
      .subscribe({
        next: result => {
          this.busy = false;
          if (!result?.success || !result.model) {
            this.error = complianceErrorText(result);
            return;
          }
          this.groups = result.model.groups;
          this.rows = result.model.tasks.map(task => this.rowOf(task));
          this.showMissing = false;
          this.clearBulk('startDate');
          this.clearBulk('workerTagId');
          this.step = 2;
        },
        error: e => this.fail(e),
      });
  }

  /** A rerun keeps the last plan where it still fits: a date not in the past, a group still offered. */
  private rowOf(task: ControlRolloutPlanTaskModel): TaskRow {
    const previous = this.rows.find(r => r.task.controlSetTemplateId === task.controlSetTemplateId)
      ?? this.storedRow(task.controlSetTemplateId);
    const startDate = previous?.startDate && previous.startDate >= this.today ? previous.startDate : '';
    const workerTagId = previous?.workerTagId != null && this.groups.some(g => g.id === previous.workerTagId)
      ? previous.workerTagId : null;
    return {task, startDate, workerTagId};
  }

  private storedRow(setTemplateId: number): Pick<TaskRow, 'startDate' | 'workerTagId'> | null {
    const rollout = this.rollout;
    if (!this.isRerun || !rollout) {
      return null;
    }
    if (!rollout.templates) {
      // A rollout saved without a plan (before E2): its one start date and group on every task.
      return {startDate: serverDate(rollout.defaultStartDate), workerTagId: rollout.defaultWorkerTagId};
    }
    const stored = rollout.templates.find(t => t.controlSetTemplateId === setTemplateId);
    return stored ? {startDate: serverDate(stored.startDate), workerTagId: stored.workerTagId} : null;
  }

  back(): void {
    this.step = 1;
    this.error = null;
  }

  cancel(): void {
    this.router.navigate([`${COMPLIANCE_MODULE_URL}/program`]).catch(() => false);
  }

  get selectedIds(): number[] {
    return this.properties.filter(p => this.selected.has(p.id)).map(p => p.id);
  }

  groupOf(id: number | null): ControlRolloutPlanGroupModel | undefined {
    return this.groups.find(g => g.id === id);
  }

  /** The chosen properties a task's group has no member on ("Har ikke adgang til X af M ejendomme"). */
  missingAccess(row: TaskRow): number {
    return this.groupOf(row.workerTagId)?.propertyIdsWithout.length ?? 0;
  }

  /** A row's date is filled when not empty; its group when not null (a group id is never falsy otherwise). */
  private isFilled(row: TaskRow, field: BulkField): boolean {
    return field === 'startDate' ? !!row.startDate : row.workerTagId !== null;
  }

  hasAny(field: BulkField): boolean {
    return this.rows.some(r => this.isFilled(r, field));
  }

  /** "Sæt på alle": the value on every task that has none (Skallen `kfaelles`/`kfgrp`). */
  private fillEmpty<F extends BulkField>(field: F, value: TaskRow[F]): void {
    this.rows.filter(r => !this.isFilled(r, field)).forEach(r => r[field] = value);
    this.afterBulk();
  }

  /** "Nulstil …": the field of every task cleared, and the bulk field with it. */
  clearField(field: BulkField): void {
    this.rows.forEach(r => {
      if (field === 'startDate') {
        r.startDate = '';
      } else {
        r.workerTagId = null;
      }
    });
    this.clearBulk(field);
    this.afterBulk();
  }

  private clearBulk(field: BulkField): void {
    if (field === 'startDate') {
      this.bulkDate = '';
    } else {
      this.bulkGroup = null;
    }
  }

  setDateOnAll(): void {
    if (this.bulkDate && this.bulkDate >= this.today) {
      this.fillEmpty('startDate', this.bulkDate);
    }
  }

  setGroupOnAll(): void {
    if (this.bulkGroup !== null) {
      this.fillEmpty('workerTagId', this.bulkGroup);
    }
  }

  /** Skallen clears the refusal once every task has its date and group, and the red marks with it. */
  private afterBulk(): void {
    this.error = null;
    if (this.rows.every(r => r.startDate && r.workerTagId !== null)) {
      this.showMissing = false;
    }
  }

  /** "Gem i Planlægning": save the rollout with the plan per task, start a run, then the run goes property by property. */
  save(): void {
    const missing = missingText(this.rows.map(r => r.startDate), this.rows.map(r => r.workerTagId));
    if (missing) {
      this.showMissing = true;
      this.error = missing;
      return;
    }
    this.busy = true;
    this.error = null;
    this.saveRollout().pipe(
      switchMap(id => id === null ? of(null) : this.service.startRun(id).pipe(map(r => ({id, r})))),
    ).subscribe({
      next: answer => {
        this.busy = false;
        if (!answer) {
          return;
        }
        if (!answer.r?.success || !answer.r.model) {
          this.error = complianceErrorText(answer.r);
          return;
        }
        this.rollout = {...this.rolloutModel(), id: answer.id};
        this.run = answer.r.model;
        this.step = 3;
      },
      error: e => this.fail(e),
    });
  }

  private rolloutModel(): ControlRolloutModel {
    const first = this.rows[0];
    return {
      id: this.rollout?.id ?? 0,
      controlSetId: this.setId,
      name: this.rollout?.name || this.setName,
      defaultStartDate: first?.startDate ?? this.today,
      defaultWorkerTagId: first?.workerTagId ?? 0,
      startHour: this.rollout?.startHour ?? NEW_START_HOUR,
      duration: this.rollout?.duration ?? NEW_DURATION,
      properties: this.selectedIds.map(propertyId => ({
        propertyId, propertyName: '', workerTagId: null, groupHasMembers: true,
      })),
      templates: this.rows.map(r => ({
        controlSetTemplateId: r.task.controlSetTemplateId, startDate: r.startDate, workerTagId: r.workerTagId,
      })),
    };
  }

  /** Emits the rollout's id, or null when the server refused (its reason is shown). */
  private saveRollout(): Observable<number | null> {
    const model = this.rolloutModel();
    const saved: Observable<{result: unknown; id: number | null}> = model.id
      ? this.service.updateRollout(model).pipe(map(result => ({result, id: result?.success ? model.id : null})))
      : this.service.createRollout(model).pipe(map(result => ({result, id: result?.success ? result.model || null : null})));
    return saved.pipe(map(({result, id}) => {
      if (id === null) {
        this.error = complianceErrorText(result);
      } else {
        // Known from here on: a run that then fails to start is retried on the same rollout, never a second one.
        this.rollout = {...model, id};
      }
      return id;
    }));
  }

  /**
   * The run ended. Finished with nothing failed, the page goes on to Planlægning (Skallen opens the saved setup);
   * otherwise it stays on the run's outcome, with "Gå til Planlægning".
   */
  onRunningChange(running: boolean, finished: boolean, failed: number): void {
    if (running) {
      return;
    }
    this.runFailed = !finished || failed > 0;
    if (!this.runFailed) {
      this.openPlanning();
    }
  }

  openPlanning(): void {
    this.router.navigate([`${COMPLIANCE_MODULE_URL}/planning`], {
      queryParams: {propertyId: this.selectedIds[0] ?? null, rolloutId: this.rollout?.id ?? null},
    }).catch(() => false);
  }

  private fail(error: unknown): void {
    this.busy = false;
    this.loading = false;
    this.error = complianceErrorText(error);
  }
}
