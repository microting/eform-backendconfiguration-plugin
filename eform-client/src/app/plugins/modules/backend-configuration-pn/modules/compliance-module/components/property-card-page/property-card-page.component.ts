import {Component, OnInit, inject} from '@angular/core';
import {MatCard} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {MatTabLink, MatTabNav, MatTabNavPanel} from '@angular/material/tabs';
import {ActivatedRoute, Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {
  PropertyCardControlsModel,
  PropertyCardModel,
  propertyAddressLine,
} from '../../models/compliance-property-card.models';
import {PropertyReadinessKey, PropertyReadinessModel} from '../../models/compliance-property-readiness.models';
import {WorkerListRow} from '../../models/compliance-workers.models';
import {requireAnswer} from '../../services/compliance-errors';
import {CompliancePropertyCardService} from '../../services/compliance-property-card.service';
import {CompliancePropertyReadinessService} from '../../services/compliance-property-readiness.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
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
import {CompliancePropertyAreasTabComponent} from '../property-areas-tab/property-areas-tab.component';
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
 * Where other pages send the admin to edit a property's places: "Stalde og områder", whose table edits them (EM-4).
 * `places=edit` opened the old places tree and is now ignored; it stays because the callers' specs assert it.
 */
export const PROPERTY_CARD_EDIT_PLACES_PARAMS = {tab: 'areas', places: 'edit'} as const;

/** The tab `?tab=` asks for; anything else opens "Stalde og områder". */
export function propertyCardTab(value: string | null): PropertyCardTab {
  return PROPERTY_CARD_TABS.find(t => t.tab === value)?.tab ?? 'areas';
}

/**
 * "Compliance (ny)" › "Ejendomme" › ‹navn› (R6): one property's existing data in four tabs. "Stalde og områder" is
 * Skallen's table of the property's areas and slurry tanks (EM-4, its own component), where they are added, edited,
 * closed and reopened; an old `?places=edit` just opens it. "Medarbejdere", "Kontroller" and "Stamdata" are
 * read-only; Stamdata has a second "Redigér stamdata" that opens the header's dialog. The tabs are the module's
 * underline tabs with a count each, as Skallen. The tab is `?tab=`, written back on a change. The slot
 * `#compliancePropertyCardReadiness` holds "Klar til drift" (N5) once it is read; it is read again after every save
 * on the card.
 */
@Component({
  selector: 'app-compliance-property-card-page',
  imports: [MatCard, MatIcon, MatTabLink, MatTabNav, MatTabNavPanel, TranslatePipe, CompliancePageTitleComponent,
    CompliancePropertyReadinessComponent, CompliancePropertyAreasTabComponent],
  // Stamdata's values sit under their labels, without the browser's dd indent.
  styles: [COMPLIANCE_TAB_STYLES, 'dd { margin: 0; }'],
  templateUrl: './property-card-page.component.html',
})
export class CompliancePropertyCardPageComponent implements OnInit {
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private cardService = inject(CompliancePropertyCardService);
  private workersService = inject(ComplianceWorkersService);
  private readinessService = inject(CompliancePropertyReadinessService);
  private dialog = inject(MatDialog);

  readonly tabs = PROPERTY_CARD_TABS;
  readonly moduleUrl = COMPLIANCE_MODULE_URL;
  readonly addressLine = propertyAddressLine;

  propertyId = 0;
  tab: PropertyCardTab = 'areas';
  card: PropertyCardModel | null = null;
  /** The property could not be read (missing, removed, or the call failed). */
  cardFailed = false;

  /** The open areas the "Stalde og områder" tab has read; null until it has. */
  areaCount: number | null = null;
  workers: WorkerListRow[] = [];
  workersLoaded = false;
  controls: PropertyCardControlsModel | null = null;
  /** "Klar til drift"; null until read (or when the read fails), and then the slot stays empty. */
  readiness: PropertyReadinessModel | null = null;

  ngOnInit(): void {
    this.propertyId = Number(this.route.snapshot.paramMap.get('id'));
    this.tab = propertyCardTab(this.route.snapshot.queryParamMap.get('tab'));
    this.reloadCard();
    this.reloadReadiness();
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

  reloadReadiness(): void {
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

  /**
   * "Redigér stamdata": R7's dialog on this property; a save reads the header and "Stamdata" again, a delete goes
   * back to the list.
   */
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
        if ((result as {deletedId?: number} | undefined)?.deletedId) {
          // "Slet ejendom" (EM-2): the card is gone, back to the list.
          this.router.navigate([`${COMPLIANCE_MODULE_URL}/properties/overview`]);
        } else if (result) {
          this.reloadCard();
          this.reloadReadiness();
        }
      });
  }

  selectTab(tab: PropertyCardTab): void {
    if (tab !== this.tab) {
      this.tab = tab;
      this.router.navigate([], {queryParams: {tab}, replaceUrl: true});
    }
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
        return this.areaCount;
      case 'workers':
        return this.workersLoaded ? this.workers.length : null;
      case 'controls':
        return this.controls?.liveControlCount ?? null;
      default:
        return null;
    }
  }
}
