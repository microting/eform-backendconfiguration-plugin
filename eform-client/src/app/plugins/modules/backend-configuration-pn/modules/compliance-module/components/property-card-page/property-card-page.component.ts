import {Component, OnInit, inject} from '@angular/core';
import {DatePipe} from '@angular/common';
import {MatCard} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {MatTabLink, MatTabNav, MatTabNavPanel} from '@angular/material/tabs';
import {ActivatedRoute, Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {finalize} from 'rxjs';
import {LOCATION_MODULE_NAME_KEYS} from '../../../tail-bite/shared/tail-bite-tree';
import {AreaTypeModel} from '../../models/compliance-area-types.models';
import {LocationModule} from '../../models/compliance-locations.models';
import {
  PropertyCardClosedAreaModel,
  PropertyCardControlsModel,
  PropertyCardModel,
  REOPEN_BLOCK_KEYS,
  propertyAddressLine,
} from '../../models/compliance-property-card.models';
import {PropertyReadinessKey, PropertyReadinessModel} from '../../models/compliance-property-readiness.models';
import {WorkerListRow} from '../../models/compliance-workers.models';
import {ComplianceAreaTypesService} from '../../services/compliance-area-types.service';
import {complianceErrorText, requireAnswer, requireSuccess} from '../../services/compliance-errors';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {CompliancePropertyCardService} from '../../services/compliance-property-card.service';
import {CompliancePropertyReadinessService} from '../../services/compliance-property-readiness.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {
  ComplianceLocationsTreeComponent,
  LOCATION_KIND_LABELS,
  LocationRow,
  flattenLocations,
} from '../locations-tree/locations-tree.component';
import {
  ComplianceMiljoeteamAssignDialogComponent,
  MiljoeteamAssignDialogData,
} from '../miljoeteam-banner/assign-dialog/assign-dialog.component';
import {COMPLIANCE_MODULE_URL, COMPLIANCE_TAB_STYLES} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';
import {
  CompliancePropertyDialogComponent,
  PropertyDialogData,
  PropertyDialogResult,
} from '../properties-page/property-dialog/property-dialog.component';
import {PROPERTY_SETUP_URL} from '../properties-page/properties-page.component';
import {CompliancePropertyReadinessComponent} from '../property-readiness/property-readiness.component';

/** The card's tabs, as `?tab=` names them. */
export type PropertyCardTab = 'areas' | 'workers' | 'controls' | 'master-data';

/** The card's tabs, with Skallen's icons. */
export const PROPERTY_CARD_TABS: {tab: PropertyCardTab; id: string; icon: string; label: string}[] = [
  {tab: 'areas', id: 'compliancePropertyCardTabAreas', icon: 'location_on', label: 'Compliance property card: Stables and areas'},
  {tab: 'workers', id: 'compliancePropertyCardTabWorkers', icon: 'group', label: 'Compliance property card: Workers'},
  {tab: 'controls', id: 'compliancePropertyCardTabControls', icon: 'fact_check', label: 'Compliance property card: Controls'},
  {tab: 'master-data', id: 'compliancePropertyCardTabMasterData', icon: 'info', label: 'Compliance property card: Master data'},
];

/** One part of the header's "CHR ‹chr› · CVR ‹cvr› · ‹ejer›": the number is bold after its label. */
export interface IdentityPart {
  label: string | null;
  value: string;
}

/**
 * The card's address for editing a property's places: "Stalde og områder" with the places tree open. Ejendomme ›
 * Områder lists only the customer's area types (GAP-omraader A), so the places of one property are edited here.
 */
export const PROPERTY_CARD_EDIT_PLACES_PARAMS = {tab: 'areas', places: 'edit'} as const;

/** The tab `?tab=` asks for; anything else opens "Stalde og områder". */
export function propertyCardTab(value: string | null): PropertyCardTab {
  return PROPERTY_CARD_TABS.find(t => t.tab === value)?.tab ?? 'areas';
}

/** "+ / − ‹modul›": the modules any of the ticked areas may use or uses, in enum order (known modules only). */
export function bulkModules(rows: LocationRow[], selected: ReadonlySet<number>): LocationModule[] {
  const modules = new Set<LocationModule>();
  for (const row of rows.filter(r => selected.has(r.location.id))) {
    [...(row.location.allowedModules ?? []), ...(row.location.modules ?? [])].forEach(m => modules.add(m));
  }
  return [...modules].filter(m => !!LOCATION_MODULE_NAME_KEYS[m]).sort((a, b) => a - b);
}

/** A closed area as "Afsluttede (n)" shows it, indented under the closed area above it. */
export interface ClosedRow {
  area: PropertyCardClosedAreaModel;
  depth: number;
}

/** The depth of each closed area: one more than the closed area above it in the list. */
export function closedRows(areas: PropertyCardClosedAreaModel[]): ClosedRow[] {
  const depths = new Map<number, number>();
  return areas.map(area => {
    const above = area.parentId === null ? undefined : depths.get(area.parentId);
    const depth = above === undefined ? 0 : above + 1;
    depths.set(area.id, depth);
    return {area, depth};
  });
}

/**
 * "Compliance (ny)" › "Ejendomme" › ‹navn› (R6): one property's existing data in four tabs. "Stalde og områder" shows
 * the open areas ("Områder"'s tree) with "+ / − ‹modul›" on the ticked ones, "Afslut" per area, and "Afsluttede (n)"
 * with "Genåbn" (R3). "Redigér steder" (`?places=edit`) swaps them for the places tree, where places are added, renamed,
 * nested and deleted. "Medarbejdere", "Kontroller" and "Stamdata" are read-only; Stamdata has a second "Redigér
 * stamdata" that opens the header's dialog. The tabs are the module's underline tabs with a count each, as Skallen. The tab is `?tab=`, written back on a
 * change. The slot `#compliancePropertyCardReadiness` holds "Klar til drift" (N5) once it is read; it is read again
 * after every save on the card.
 */
@Component({
  selector: 'app-compliance-property-card-page',
  imports: [DatePipe, MatCard, MatIcon, MatTabLink, MatTabNav, MatTabNavPanel, TranslatePipe, CompliancePageTitleComponent,
    CompliancePropertyReadinessComponent, ComplianceLocationsTreeComponent],
  // Stamdata's values sit under their labels, without the browser's dd indent.
  styles: [COMPLIANCE_TAB_STYLES, 'dd { margin: 0; }'],
  providers: [ComplianceAreaTypesService],
  templateUrl: './property-card-page.component.html',
})
export class CompliancePropertyCardPageComponent implements OnInit {
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private cardService = inject(CompliancePropertyCardService);
  private locationsService = inject(ComplianceLocationsService);
  private areaTypesService = inject(ComplianceAreaTypesService);
  private workersService = inject(ComplianceWorkersService);
  private readinessService = inject(CompliancePropertyReadinessService);
  private dialog = inject(MatDialog);

  readonly tabs = PROPERTY_CARD_TABS;
  readonly kindLabels = LOCATION_KIND_LABELS;
  readonly moduleNameKeys = LOCATION_MODULE_NAME_KEYS;
  readonly moduleUrl = COMPLIANCE_MODULE_URL;
  readonly addressLine = propertyAddressLine;
  readonly reopenBlockKeys = REOPEN_BLOCK_KEYS;

  propertyId = 0;
  tab: PropertyCardTab = 'areas';
  card: PropertyCardModel | null = null;
  /** The property could not be read (missing, removed, or the call failed). */
  cardFailed = false;

  areaTypes = new Map<number, AreaTypeModel>();
  rows: LocationRow[] = [];
  areasLoaded = false;
  closed: ClosedRow[] = [];
  /** "Redigér steder": the places tree is shown instead of the open and closed areas. */
  editPlaces = false;
  /** "Afsluttede (n)" is shown instead of the open areas. */
  showClosed = false;
  selected = new Set<number>();
  /** A write is on its way: one runs at a time. */
  saving = false;
  /** The area whose "Afslut" waits for "Afslut dem først?", with its live controls. */
  closing: LocationRow | null = null;
  error: string | null = null;
  /** The areas "+ / − ‹modul›" left as they were, with the reason. */
  refused: {name: string; message: string}[] = [];

  workers: WorkerListRow[] = [];
  workersLoaded = false;
  controls: PropertyCardControlsModel | null = null;
  /** "Klar til drift"; null until read (or when the read fails), and then the slot stays empty. */
  readiness: PropertyReadinessModel | null = null;

  ngOnInit(): void {
    this.propertyId = Number(this.route.snapshot.paramMap.get('id'));
    const params = this.route.snapshot.queryParamMap;
    this.tab = propertyCardTab(params.get('tab'));
    this.editPlaces = this.tab === 'areas' && params.get('places') === PROPERTY_CARD_EDIT_PLACES_PARAMS.places;
    this.reloadCard();
    this.reloadReadiness();
    this.areaTypesService.list().subscribe({
      next: result => this.areaTypes = new Map((result?.success ? result.model ?? [] : []).map(t => [t.id, t])),
    });
    this.reloadAreas();
    this.reloadWorkers();
    this.cardService.controls(this.propertyId).subscribe({
      next: result => this.controls = result?.success ? result.model : null,
    });
  }

  private reloadWorkers(): void {
    this.workersService.list({tab: 'active', propertyId: this.propertyId}).subscribe({
      next: result => {
        this.workers = result?.success ? result.model?.rows ?? [] : [];
        this.workersLoaded = true;
      },
      error: () => this.workersLoaded = true,
    });
  }

  private reloadCard(): void {
    this.cardService.get(this.propertyId).pipe(requireAnswer()).subscribe({
      next: result => {
        this.card = result?.success ? result.model : null;
        this.cardFailed = !this.card;
      },
      error: () => this.cardFailed = true,
    });
  }

  private reloadReadiness(): void {
    this.readinessService.get(this.propertyId).subscribe({
      next: result => this.readiness = result?.success ? result.model : null,
      error: () => this.readiness = null,
    });
  }

  /** A missing item's button: where Skallen sends it (spec 2026-12-26-compliance-n5-readiness-design.md). */
  onReadinessAction(key: PropertyReadinessKey): void {
    switch (key) {
      case 'masterData':
        this.editMasterData();
        break;
      case 'areas':
        this.router.navigate([PROPERTY_SETUP_URL]);
        break;
      case 'workers':
        this.selectTab('workers');
        break;
      case 'miljoeteam':
        this.assignMiljoeteam();
        break;
      case 'controls':
        this.router.navigate([`${COMPLIANCE_MODULE_URL}/program`]);
        break;
    }
  }

  /** R11's "Tildel Miljøteam på ‹ejendom›" while Miljøteam is ok, else Grupper (which sets Miljøteam up). */
  private assignMiljoeteam(): void {
    const tagId = this.readiness?.miljoeteamTagId;
    const card = this.card;
    if (tagId == null || !card) {
      this.router.navigate([`${COMPLIANCE_MODULE_URL}/worker-groups`]);
      return;
    }
    const data: MiljoeteamAssignDialogData = {property: {id: card.id, name: card.name, city: card.city}, tagId};
    this.dialog.open<ComplianceMiljoeteamAssignDialogComponent, MiljoeteamAssignDialogData, string>(
      ComplianceMiljoeteamAssignDialogComponent, {data, minWidth: 560, maxWidth: '95vw'})
      .afterClosed().subscribe(result => {
        if (result) {
          this.reloadReadiness();
          this.reloadWorkers();
        }
      });
  }

  /** "Redigér stamdata": R7's dialog on this property; a save reads the header and "Stamdata" again. */
  editMasterData(): void {
    const card = this.card;
    if (!card) {
      return;
    }
    // Card → overview row: the dialog does not edit the overview's area summary, so it is left empty.
    const data: PropertyDialogData = {row: {...card, openTypedAreaCount: 0, typeColours: []}};
    this.dialog.open<CompliancePropertyDialogComponent, PropertyDialogData, PropertyDialogResult>(
      CompliancePropertyDialogComponent, {data, minWidth: 640, maxWidth: '95vw'})
      .afterClosed().subscribe(result => {
        if (result) {
          this.reloadCard();
          this.reloadReadiness();
        }
      });
  }

  selectTab(tab: PropertyCardTab): void {
    if (tab !== this.tab) {
      this.tab = tab;
      this.editPlaces = false;
      this.router.navigate([], {queryParams: {tab}, replaceUrl: true});
    }
  }

  /** "Redigér steder" / "Tilbage til områderne": the places tree or the areas; written back as `?places=edit`. */
  toggleEditPlaces(): void {
    this.editPlaces = !this.editPlaces;
    this.selected.clear();
    this.closing = null;
    this.clearMessages();
    const queryParams = this.editPlaces ? PROPERTY_CARD_EDIT_PLACES_PARAMS : {tab: this.tab};
    this.router.navigate([], {queryParams, replaceUrl: true});
  }

  /** A link to another page of the module, through the router (as the module tabs). */
  go(event: Event, page: string): void {
    event.preventDefault();
    this.open(page);
  }

  /** A button to another page of the module. */
  open(page: string): void {
    this.router.navigate([`${COMPLIANCE_MODULE_URL}/${page}`]);
  }

  /** The header's "CHR ‹chr› · CVR ‹cvr› · ‹ejer›", leaving out what is missing. */
  get identity(): IdentityPart[] {
    const card = this.card;
    if (!card) {
      return [];
    }
    const parts: IdentityPart[] = [
      {label: 'CHR', value: card.chr ?? ''},
      {label: 'CVR', value: card.cvr ?? ''},
      {label: null, value: card.ownerName ?? ''},
    ];
    return parts.filter(p => !!p.value);
  }

  /** A tab's count once it is read: the open areas, the workers with access, the active controls; none on Stamdata. */
  tabCount(tab: PropertyCardTab): number | null {
    switch (tab) {
      case 'areas':
        return this.areasLoaded ? this.rows.length : null;
      case 'workers':
        return this.workersLoaded ? this.workers.length : null;
      case 'controls':
        return this.controls?.liveControlCount ?? null;
      default:
        return null;
    }
  }

  typeOf(areaTypeId: number | null | undefined): AreaTypeModel | undefined {
    return areaTypeId == null ? undefined : this.areaTypes.get(areaTypeId);
  }

  // ------------------------------------------------------------------ areas

  /** Reads the open and the closed areas again; `afterTree` runs once the open ones are read. */
  reloadAreas(afterTree?: () => void): void {
    this.locationsService.getTree(this.propertyId).subscribe({
      next: result => {
        if (result?.success) {
          this.rows = flattenLocations(result.model ?? []);
          const open = new Set(this.rows.map(r => r.location.id));
          this.selected = new Set([...this.selected].filter(id => open.has(id)));
          afterTree?.();
        } else {
          this.showError(result);
        }
        this.areasLoaded = true;
      },
      error: e => {
        this.showError(e);
        this.areasLoaded = true;
      },
    });
    this.cardService.closedAreas(this.propertyId).subscribe({
      next: result => {
        if (result?.success) {
          this.closed = closedRows(result.model ?? []);
        }
      },
    });
  }

  toggleSelected(id: number): void {
    if (!this.selected.delete(id)) {
      this.selected.add(id);
    }
  }

  get bulkModules(): LocationModule[] {
    return bulkModules(this.rows, this.selected);
  }

  setModuleOnSelected(module: LocationModule, enabled: boolean): void {
    if (this.saving || !this.selected.size) {
      return;
    }
    this.clearMessages();
    this.saving = true;
    const names = new Map(this.rows.map(r => [r.location.id, r.location.name]));
    this.locationsService.setModuleOnMany(this.propertyId, {locationIds: [...this.selected], module, enabled})
      .pipe(requireSuccess(), finalize(() => this.saving = false))
      .subscribe({
        next: result => {
          this.refused = (result.model?.refused ?? [])
            .map(r => ({name: names.get(r.locationId) ?? String(r.locationId), message: r.message}));
          this.reloadAreas();
        },
        error: e => this.onWriteError(e),
      });
  }

  /** "Afslut": with live controls on the area or below it, ask "Afslut dem først?" first. */
  askClose(row: LocationRow): void {
    this.clearMessages();
    if (row.subtreeControls > 0) {
      this.closing = row;
      return;
    }
    this.close(row, false);
  }

  confirmClose(): void {
    const row = this.closing;
    this.closing = null;
    if (row) {
      this.close(row, true);
    }
  }

  private close(row: LocationRow, closeControls: boolean): void {
    if (this.saving) {
      return;
    }
    this.saving = true;
    this.cardService.close(row.location.id, closeControls)
      .pipe(requireSuccess(), finalize(() => this.saving = false))
      .subscribe({
        next: () => this.afterAreaSave(),
        error: e => {
          if (closeControls) {
            this.onWriteError(e);
            return;
          }
          // The 409 for controls the tree did not show yet reaches the page without its status (the host's
          // HttpErrorInterceptor completes it without a value), so read the tree again: live controls now on the
          // area or below it ask "Afslut dem først?"; any other refusal is shown as it is.
          this.reloadAreas(() => {
            const now = this.rows.find(r => r.location.id === row.location.id);
            if (now && now.subtreeControls > 0) {
              this.closing = now;
            } else {
              this.showError(e);
            }
          });
        },
      });
  }

  reopen(area: PropertyCardClosedAreaModel): void {
    if (this.saving || area.reopenBlockedBy) {
      return;
    }
    this.clearMessages();
    this.saving = true;
    this.cardService.reopen(area.id).pipe(requireSuccess(), finalize(() => this.saving = false)).subscribe({
      next: () => this.afterAreaSave(),
      error: e => this.onWriteError(e),
    });
  }

  /**
   * "Afslut", "Genåbn" or a write in the places tree went through: the areas and "Stalde og områder" of "Klar til
   * drift" may have changed.
   */
  afterAreaSave(): void {
    this.reloadAreas();
    this.reloadReadiness();
  }

  /** A refused or failed write: its reason, and the areas read again (they may have changed). */
  private onWriteError(error: unknown): void {
    this.showError(error);
    this.reloadAreas();
  }

  private showError(error: unknown): void {
    this.error = complianceErrorText(error);
  }

  private clearMessages(): void {
    this.error = null;
    this.refused = [];
  }
}
