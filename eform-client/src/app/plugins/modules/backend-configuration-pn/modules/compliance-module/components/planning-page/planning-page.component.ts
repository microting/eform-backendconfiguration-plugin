import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatDialog} from '@angular/material/dialog';
import {MatCard} from '@angular/material/card';
import {ActivatedRoute, Params, Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, concatMap, map, of} from 'rxjs';
import {CommonDictionaryModel} from 'src/app/common/models';
import {BackendConfigurationPnPropertiesService} from '../../../../services';
import {
  CompliancePlanningModel,
  ControlActionResultModel,
  ControlChange,
  ControlEffectiveState,
  ControlPlanningAction,
  ControlPlanningActionModel,
  ControlPlanningRowModel,
  formatStartDate,
} from '../../models/compliance-planning.models';
import {CompliancePlanningService} from '../../services/compliance-planning.service';
import {COMPLIANCE_GENERIC_ERROR, complianceErrorMessage} from '../../services/compliance-templates.service';
import {COMPLIANCE_MODULE_URL, ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';
import {ComplianceOwnPointsRowComponent} from '../own-points-row/own-points-row.component';
import {PROPERTY_CARD_EDIT_PLACES_PARAMS} from '../property-card-page/property-card-page.component';
import {
  ComplianceStartDialogComponent,
  StartDialogData,
  StartDialogResult,
} from '../start-dialog/start-dialog.component';

// Moved to the models (the Status side panel uses it too); kept here for the existing importers.
export {formatStartDate};

export const CONTROL_STATE_LABELS: Record<ControlEffectiveState, string> = {
  [ControlEffectiveState.NotStarted]: 'Compliance module: Not started',
  [ControlEffectiveState.Running]: 'Compliance module: Running',
  [ControlEffectiveState.Paused]: 'Compliance module: Paused',
  [ControlEffectiveState.Closed]: 'Compliance module: Closed',
  [ControlEffectiveState.PausedOutside]: 'Compliance module: Paused outside Compliance',
  [ControlEffectiveState.RunningOutside]: 'Compliance module: Running (started outside Compliance)',
  [ControlEffectiveState.DeletedOutside]: 'Compliance module: Deleted outside Compliance',
  [ControlEffectiveState.NotCreated]: 'Compliance module: Not created yet',
};

/** The workspace badge colour of each state (eform-client/src/scss/components/_workspace-utilities.scss). */
export const CONTROL_STATE_BADGES: Record<ControlEffectiveState, string> = {
  [ControlEffectiveState.NotStarted]: 'badge-neutral',
  [ControlEffectiveState.Running]: 'badge-success',
  [ControlEffectiveState.Paused]: 'badge-warning',
  [ControlEffectiveState.Closed]: 'badge-neutral',
  [ControlEffectiveState.PausedOutside]: 'badge-warning',
  [ControlEffectiveState.RunningOutside]: 'badge-warning',
  [ControlEffectiveState.DeletedOutside]: 'badge-error',
  [ControlEffectiveState.NotCreated]: 'badge-error',
};

/** The states each selection action acts on: the link follows the task first (ControlEffectiveStateReader). */
const ACTS_ON: Record<'start' | 'pause' | 'resume' | 'close', ControlEffectiveState[]> = {
  start: [ControlEffectiveState.NotStarted],
  pause: [ControlEffectiveState.Running, ControlEffectiveState.RunningOutside],
  resume: [ControlEffectiveState.Paused, ControlEffectiveState.PausedOutside],
  close: [
    ControlEffectiveState.NotStarted, ControlEffectiveState.Running, ControlEffectiveState.Paused,
    ControlEffectiveState.PausedOutside, ControlEffectiveState.RunningOutside, ControlEffectiveState.DeletedOutside,
    ControlEffectiveState.NotCreated,
  ],
};

/** "Opret igen" is for closed controls and removed tasks; a task not made yet is "Kør igen"'s (server refuses). */
const RECREATABLE = [ControlEffectiveState.Closed, ControlEffectiveState.DeletedOutside];

/** Own points can be added while the control's task exists and is not closed. */
const NO_OWN_POINTS = [ControlEffectiveState.Closed, ControlEffectiveState.DeletedOutside, ControlEffectiveState.NotCreated];

/** "Hver uge → Hver måned; Staldfolk → Malkere" as its from/to parts; null for a part that is not "a → b". */
export function pendingParts(text: string): {from: string; to: string; raw: string}[] {
  return text.split('; ').filter(Boolean).map(raw => {
    const [from, to, ...rest] = raw.split(' → ');
    return to !== undefined && !rest.length ? {from, to, raw} : {from: '', to: '', raw};
  });
}

/**
 * "Planlægning": a property's controls with place, rhythm, start, group, effective state and the rollout's change.
 * The selection is started ("Start valgte", start dialog), paused, resumed (dialog notice) or closed; a pending
 * template change waits for "Anvend"; closed or removed controls offer "Opret igen". "Udeladt" lists the running
 * controls a rollout no longer wants, each with "Luk". Every action goes through POST planning/actions, and each
 * control's refusal is shown as the server words it.
 */
@Component({
  selector: 'app-compliance-planning-page',
  imports: [
    FormsModule, MatCard, TranslatePipe, ComplianceModuleTabsComponent, CompliancePageTitleComponent,
    ComplianceOwnPointsRowComponent,
  ],
  templateUrl: './planning-page.component.html',
})
export class CompliancePlanningPageComponent implements OnInit {
  private service = inject(CompliancePlanningService);
  private propertiesService = inject(BackendConfigurationPnPropertiesService);
  private dialog = inject(MatDialog);
  private router = inject(Router);
  private route = inject(ActivatedRoute);

  readonly stateLabels = CONTROL_STATE_LABELS;
  readonly stateBadges = CONTROL_STATE_BADGES;
  readonly ControlChange = ControlChange;
  readonly formatStartDate = formatStartDate;
  readonly pendingParts = pendingParts;

  properties: CommonDictionaryModel[] = [];
  propertyId: number | null = null;
  /** A setup opened in Planlægning's list (`?rolloutId=`, E2): only its properties and the controls it made. */
  rolloutId: number | null = null;
  setupName: string | null = null;
  planning: CompliancePlanningModel = {controls: [], leftOut: []};
  loaded = false;
  selected = new Set<number>();

  /** The row whose "Anvend" waits for confirmation. */
  applying: ControlPlanningRowModel | null = null;
  /** The controls whose "Luk" waits for confirmation. */
  closingIds: number[] | null = null;
  /** "<control>: <the server's reason>" per refused control of the last action. */
  failures: string[] = [];
  error: string | null = null;

  ngOnInit(): void {
    // `?propertyId=` (the way back from "Områder") opens that property; none, or an unknown one, opens the first.
    const params = this.route.snapshot.queryParamMap;
    const wanted = Number(params.get('propertyId'));
    this.rolloutId = Number(params.get('rolloutId')) || null;
    const properties: Observable<CommonDictionaryModel[]> = this.rolloutId
      ? this.service.getSetups().pipe(map(result => {
        const setup = result?.success ? result.model?.find(s => s.rolloutId === this.rolloutId) : undefined;
        this.setupName = setup?.name ?? null;
        return (setup?.properties ?? []).map(p => ({id: p.propertyId, name: p.propertyName}) as CommonDictionaryModel);
      }))
      : this.propertiesService.getAllPropertiesDictionary().pipe(map(result => result?.success ? result.model ?? [] : []));
    properties.subscribe(list => {
      this.properties = list;
      const property = this.properties.find(p => p.id === wanted) ?? this.properties[0];
      if (property) {
        this.onPropertyChange(property.id);
      }
    });
  }

  /** "← Planlægning": back to the list of setups. */
  backToSetups(): void {
    this.router.navigate([`${COMPLIANCE_MODULE_URL}/planning`]).catch(() => false);
  }

  /**
   * The admin picks a property. An address that already names one (`?propertyId=`, written by "Områder") is kept in
   * step, replacing its history entry, so a refresh opens the picked property; an address without one is left alone.
   */
  pickProperty(propertyId: number | string): void {
    this.onPropertyChange(propertyId);
    if (this.rolloutId || this.route.snapshot.queryParamMap.has('propertyId')) {
      this.router.navigate([], {queryParams: this.addressParams(this.propertyId!), replaceUrl: true}).catch(() => false);
    }
  }

  /** The address of the property shown: with the setup when it was opened from one (`?rolloutId=`). */
  private addressParams(propertyId: number): Params {
    return this.rolloutId ? {propertyId, rolloutId: this.rolloutId} : {propertyId};
  }

  onPropertyChange(propertyId: number | string): void {
    this.propertyId = Number(propertyId);
    this.selected.clear();
    this.applying = null;
    this.failures = [];
    this.reload();
  }

  reload(): void {
    // A waiting "Luk" holds ids from the list as it was; a new read drops it.
    this.closingIds = null;
    if (this.propertyId == null) {
      return;
    }
    const read = this.rolloutId
      ? this.service.getPlanning(this.propertyId, this.rolloutId)
      : this.service.getPlanning(this.propertyId);
    read.subscribe({
      next: result => {
        if (result?.success) {
          this.planning = {controls: result.model?.controls ?? [], leftOut: result.model?.leftOut ?? []};
          const ids = new Set(this.planning.controls.map(r => r.linkId));
          this.selected = new Set([...this.selected].filter(id => ids.has(id)));
        } else {
          this.showError(result);
        }
        this.loaded = true;
      },
      error: e => this.showError(e),
    });
  }

  toggle(row: ControlPlanningRowModel): void {
    if (!this.selected.delete(row.linkId)) {
      this.selected.add(row.linkId);
    }
  }

  get allSelected(): boolean {
    return this.planning.controls.length > 0 && this.selected.size === this.planning.controls.length;
  }

  toggleAll(): void {
    this.selected = this.allSelected ? new Set() : new Set(this.planning.controls.map(r => r.linkId));
  }

  /** The selected rows the action acts on, in list order. */
  selectedFor(action: keyof typeof ACTS_ON): ControlPlanningRowModel[] {
    return this.planning.controls.filter(r => this.selected.has(r.linkId) && ACTS_ON[action].includes(r.state));
  }

  /** The translation key of the row's state; the server's Danish text for a state this client does not know. */
  stateLabel(row: ControlPlanningRowModel): string {
    return this.stateLabels[row.state] || row.stateText;
  }

  canRecreate(row: ControlPlanningRowModel): boolean {
    return RECREATABLE.includes(row.state);
  }

  canAddOwnPoints(row: ControlPlanningRowModel): boolean {
    return !NO_OWN_POINTS.includes(row.state);
  }

  // ------------------------------------------------------------------ actions

  openStart(): void {
    const rows = this.selectedFor('start');
    this.openStartDialog('start', rows)?.subscribe((result?: StartDialogResult | true) => {
      if (result && result !== true) {
        this.runAll(this.startRows(rows, result));
      }
    });
  }

  openResume(): void {
    const rows = this.selectedFor('resume');
    this.openStartDialog('resume', rows)?.subscribe(result => {
      if (result === true) {
        this.act(ControlPlanningAction.Resume, rows.map(r => r.linkId));
      }
    });
  }

  pause(): void {
    this.act(ControlPlanningAction.Pause, this.selectedFor('pause').map(r => r.linkId));
  }

  closeSelected(): void {
    this.askClose(this.selectedFor('close').map(r => r.linkId));
  }

  closeLeftOut(row: ControlPlanningRowModel): void {
    this.askClose([row.linkId]);
  }

  /** "Luk" is final for the control: it asks "Luk kontrollerne?" first. */
  private askClose(linkIds: number[]): void {
    this.applying = null;
    this.closingIds = linkIds.length ? linkIds : null;
  }

  confirmClose(): void {
    const linkIds = this.closingIds;
    this.closingIds = null;
    if (linkIds) {
      this.act(ControlPlanningAction.Close, linkIds);
    }
  }

  recreate(row: ControlPlanningRowModel): void {
    this.act(ControlPlanningAction.Recreate, [row.linkId]);
  }

  askApply(row: ControlPlanningRowModel): void {
    this.closingIds = null;
    this.applying = row;
  }

  confirmApply(): void {
    const row = this.applying;
    this.applying = null;
    if (row) {
      this.act(ControlPlanningAction.ApplyPending, [row.linkId]);
    }
  }

  /**
   * "Områder": the property's places, on its property card ("Stalde og områder" › "Redigér steder"; Ejendomme ›
   * Områder lists only the customer's types). The property is written to this page's address first (picking a
   * property only keeps a property already there in step), so Back from the card returns to it. The second navigation
   * waits for the first: started at once, it would cancel it.
   */
  openLocations(): void {
    const propertyId = this.propertyId;
    if (propertyId == null) {
      return;
    }
    // Back from "Områder" returns to the setup's view when it was opened from one.
    this.router.navigate([], {queryParams: this.addressParams(propertyId), replaceUrl: true})
      .catch(() => false)
      .then(() => this.router.navigate([COMPLIANCE_MODULE_URL, 'properties', propertyId],
        {queryParams: PROPERTY_CARD_EDIT_PLACES_PARAMS}));
  }

  private act(action: ControlPlanningAction, linkIds: number[]): void {
    if (!linkIds.length) {
      return;
    }
    this.runAll(this.apply({action, linkIds}));
  }

  /** One action's per-control results; a refusal of the whole request is an error. */
  private apply(model: ControlPlanningActionModel): Observable<ControlActionResultModel[]> {
    return this.service.applyAction(model).pipe(map(result => {
      if (!result?.success) {
        throw result;
      }
      return result.model ?? [];
    }));
  }

  /**
   * "Start valgte": the group change first, only for the rows in another group (the server checks its members), then
   * the start with the chosen date for every row whose group change was not refused. Both results are returned.
   */
  private startRows(rows: ControlPlanningRowModel[], result: StartDialogResult): Observable<ControlActionResultModel[]> {
    const regroupIds = rows.filter(r => r.workerTagId !== result.workerTagId).map(r => r.linkId);
    const regroup = regroupIds.length
      ? this.apply({action: ControlPlanningAction.ChangeGroup, linkIds: regroupIds, workerTagId: result.workerTagId})
      : of([]);
    return regroup.pipe(concatMap(first => {
      const refused = new Set(first.filter(r => !r.success).map(r => r.linkId));
      const startIds = rows.map(r => r.linkId).filter(id => !refused.has(id));
      const start = startIds.length
        ? this.apply({action: ControlPlanningAction.Start, linkIds: startIds, startDate: result.startDate})
        : of([]);
      return start.pipe(map(second => [...first, ...second]));
    }));
  }

  /** The start dialog in either mode; undefined when there is nothing to act on. */
  private openStartDialog(mode: StartDialogData['mode'], rows: ControlPlanningRowModel[])
    : Observable<StartDialogResult | true | undefined> | undefined {
    if (!rows.length || this.propertyId == null) {
      return undefined;
    }
    this.closingIds = null;
    const data: StartDialogData = {mode, propertyId: this.propertyId, rows};
    return this.dialog.open<ComplianceStartDialogComponent, StartDialogData, StartDialogResult | true>(
      ComplianceStartDialogComponent, {data, minWidth: 420}).afterClosed();
  }

  private runAll(results: Observable<ControlActionResultModel[]>): void {
    this.closingIds = null;
    this.error = null;
    this.failures = [];
    results.subscribe({
      next: all => {
        const names = new Map([...this.planning.controls, ...this.planning.leftOut].map(r => [r.linkId, r.name]));
        this.failures = all.filter(r => !r.success)
          .map(r => `${names.get(r.linkId) ?? r.linkId}: ${r.message}`);
        this.selected.clear();
        this.reload();
      },
      error: e => {
        this.showError(e);
        this.reload();
      },
    });
  }

  private showError(error: unknown): void {
    this.error = complianceErrorMessage(error) ?? COMPLIANCE_GENERIC_ERROR;
  }
}
