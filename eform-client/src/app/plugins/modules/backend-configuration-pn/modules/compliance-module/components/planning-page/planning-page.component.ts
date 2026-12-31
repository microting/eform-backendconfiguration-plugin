import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatDialog} from '@angular/material/dialog';
import {MatIconButton} from '@angular/material/button';
import {MatCard} from '@angular/material/card';
import {MatIcon} from '@angular/material/icon';
import {MatMenu, MatMenuItem, MatMenuTrigger} from '@angular/material/menu';
import {ActivatedRoute, Params, Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, map} from 'rxjs';
import {CommonDictionaryModel} from 'src/app/common/models';
import {
  BackendConfigurationPnPropertiesService,
  BackendConfigurationPnWorkerTagsService,
  WorkerTagModel,
} from '../../../../services';
import {
  CompliancePlanningModel,
  ControlActionResultModel,
  ControlChange,
  ControlEffectiveState,
  ControlPlanningAction,
  ControlPlanningActionModel,
  ControlPlanningRowModel,
  PAUSED_STATES,
  RUNNING_STATES,
  formatStartDate,
} from '../../models/compliance-planning.models';
import {serverDate} from '../../models/compliance-rollouts.models';
import {CompliancePlanningService} from '../../services/compliance-planning.service';
import {COMPLIANCE_GENERIC_ERROR, complianceErrorMessage} from '../../services/compliance-templates.service';
import {COMPLIANCE_MODULE_URL, ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';
import {ComplianceOwnPointsRowComponent} from '../own-points-row/own-points-row.component';
import {ComplianceStartDialogComponent} from '../start-dialog/start-dialog.component';
import {ComplianceStateChipsComponent} from '../state-chips/state-chips.component';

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

/** The states "Luk" acts on: the link follows the task first (ControlEffectiveStateReader). */
const CLOSABLE: ControlEffectiveState[] = [
  ControlEffectiveState.NotStarted, ControlEffectiveState.Running, ControlEffectiveState.Paused,
  ControlEffectiveState.PausedOutside, ControlEffectiveState.RunningOutside, ControlEffectiveState.DeletedOutside,
  ControlEffectiveState.NotCreated,
];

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
 * "Planlægning" on a property (Skallen `kontroller_mine.html`): one card per control with its place and rhythm, the
 * assigned group ("Tildel" picks one of the property's groups), the start date, the state and "Start opgave" / "Sæt
 * på pause" / "Genoptag"; "Luk" and "Opret igen" are in the card's menu. The head has "Alle planlagt" and "Start N
 * planlagte". A pending template change waits for "Anvend"; "Udeladt" lists the running controls a rollout no
 * longer wants, each with "Luk". Every action goes through POST planning/actions, and each control's refusal is shown
 * as the server words it. The page has no "Områder" and no place column (UI only; the places stay on the property).
 */
@Component({
  selector: 'app-compliance-planning-page',
  imports: [
    FormsModule, MatCard, MatIcon, MatIconButton, MatMenu, MatMenuItem, MatMenuTrigger, TranslatePipe,
    ComplianceModuleTabsComponent, CompliancePageTitleComponent, ComplianceOwnPointsRowComponent,
    ComplianceStateChipsComponent,
  ],
  templateUrl: './planning-page.component.html',
})
export class CompliancePlanningPageComponent implements OnInit {
  private service = inject(CompliancePlanningService);
  private propertiesService = inject(BackendConfigurationPnPropertiesService);
  private workerTagsService = inject(BackendConfigurationPnWorkerTagsService);
  private dialog = inject(MatDialog);
  private router = inject(Router);
  private route = inject(ActivatedRoute);

  readonly stateLabels = CONTROL_STATE_LABELS;
  readonly stateBadges = CONTROL_STATE_BADGES;
  readonly ControlChange = ControlChange;
  readonly ControlEffectiveState = ControlEffectiveState;
  readonly formatStartDate = formatStartDate;
  readonly pendingParts = pendingParts;

  properties: CommonDictionaryModel[] = [];
  propertyId: number | null = null;
  /** A setup opened in Planlægning's list (`?rolloutId=`, E2): only its properties and the controls it made. */
  rolloutId: number | null = null;
  setupName: string | null = null;
  propertyName = '';
  planning: CompliancePlanningModel = {controls: [], leftOut: []};
  /** What the head and the cards count, worked out once per read (see summarize). */
  plannedRows: ControlPlanningRowModel[] = [];
  startableRows: ControlPlanningRowModel[] = [];
  runningCount = 0;
  pausedCount = 0;
  loaded = false;
  /** The property's groups with live members: what "Tildel" offers. */
  groups: WorkerTagModel[] = [];
  groupsLoaded = false;
  /** The card whose group picker is open. */
  assigningId: number | null = null;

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
    this.propertyName = this.properties.find(p => p.id === this.propertyId)?.name ?? '';
    this.applying = null;
    this.assigningId = null;
    this.failures = [];
    this.groups = [];
    this.groupsLoaded = false;
    this.loadGroups();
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
          this.summarize();
        } else {
          this.showError(result);
        }
        this.loaded = true;
      },
      error: e => this.showError(e),
    });
  }

  private loadGroups(): void {
    const propertyId = this.propertyId;
    if (propertyId == null) {
      return;
    }
    this.workerTagsService.getWorkerTags(propertyId).subscribe(result => {
      if (propertyId !== this.propertyId) {
        return;
      }
      this.groups = result?.success ? (result.model ?? []).filter(g => (g.memberSiteIds?.length ?? 0) > 0) : [];
      this.groupsLoaded = true;
    });
  }

  /** The head's counts: planned (a start date and a group), startable (not started and planned), running, paused. */
  private summarize(): void {
    const controls = this.planning.controls;
    this.plannedRows = controls.filter(r => this.isPlanned(r));
    this.startableRows = this.plannedRows.filter(r => r.state === ControlEffectiveState.NotStarted);
    this.runningCount = controls.filter(r => this.canPause(r)).length;
    this.pausedCount = controls.filter(r => this.canResume(r)).length;
  }

  /** "Alle planlagt" (green) or "k af n planlagt" (neutral). */
  get plannedChip(): {badge: string; key: string} {
    return this.plannedRows.length === this.planning.controls.length
      ? {badge: 'badge-success', key: 'Compliance module: All planned'}
      : {badge: 'badge-neutral', key: 'Compliance module: {{done}} of {{n}} planned'};
  }

  /** A start date and a group are set: the card can be started. */
  isPlanned(row: ControlPlanningRowModel): boolean {
    return !!serverDate(row.startDate) && row.workerTagId > 0;
  }

  canPause(row: ControlPlanningRowModel): boolean {
    return RUNNING_STATES.includes(row.state);
  }

  canResume(row: ControlPlanningRowModel): boolean {
    return PAUSED_STATES.includes(row.state);
  }

  canClose(row: ControlPlanningRowModel): boolean {
    return CLOSABLE.includes(row.state);
  }

  /** The start date as the date input takes it: "yyyy-MM-dd", empty for none. */
  dateValue(row: ControlPlanningRowModel): string {
    return serverDate(row.startDate).slice(0, 10);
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

  /** "Start opgave": the card's own start date and group (the server checks both). */
  startRow(row: ControlPlanningRowModel): void {
    this.act(ControlPlanningAction.Start, [row.linkId]);
  }

  /** "Start N planlagte": every not started card with a start date and a group. */
  startPlanned(): void {
    this.act(ControlPlanningAction.Start, this.startableRows.map(r => r.linkId));
  }

  pauseRow(row: ControlPlanningRowModel): void {
    this.act(ControlPlanningAction.Pause, [row.linkId]);
  }

  /** "Genoptag" tells first that dates in the pause come back overdue. */
  resumeRow(row: ControlPlanningRowModel): void {
    this.closingIds = null;
    this.dialog.open<ComplianceStartDialogComponent, {rows: ControlPlanningRowModel[]}, true>(
      ComplianceStartDialogComponent, {data: {rows: [row]}, minWidth: 420}).afterClosed().subscribe(result => {
      if (result === true) {
        this.act(ControlPlanningAction.Resume, [row.linkId]);
      }
    });
  }

  closeRow(row: ControlPlanningRowModel): void {
    this.askClose([row.linkId]);
  }

  toggleAssign(row: ControlPlanningRowModel): void {
    this.assigningId = this.assigningId === row.linkId ? null : row.linkId;
  }

  /** "Tildel": the picked group replaces the card's group (the server checks its members on the property). */
  assign(row: ControlPlanningRowModel, workerTagId: number): void {
    this.assigningId = null;
    if (workerTagId === row.workerTagId) {
      return;
    }
    this.runAll(this.apply({action: ControlPlanningAction.ChangeGroup, linkIds: [row.linkId], workerTagId}));
  }

  changeStartDate(row: ControlPlanningRowModel, value: string): void {
    if (!value || value === this.dateValue(row)) {
      return;
    }
    this.runAll(this.apply({action: ControlPlanningAction.ChangeStartDate, linkIds: [row.linkId], startDate: value}));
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

  private runAll(results: Observable<ControlActionResultModel[]>): void {
    this.closingIds = null;
    this.error = null;
    this.failures = [];
    results.subscribe({
      next: all => {
        const names = new Map([...this.planning.controls, ...this.planning.leftOut].map(r => [r.linkId, r.name]));
        this.failures = all.filter(r => !r.success)
          .map(r => `${names.get(r.linkId) ?? r.linkId}: ${r.message}`);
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
