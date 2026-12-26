import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCard} from '@angular/material/card';
import {ActivatedRoute, Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {CommonDictionaryModel} from 'src/app/common/models';
import {BackendConfigurationPnPropertiesService} from '../../../../services';
import {ComplianceAreaTypesService} from '../../services/compliance-area-types.service';
import {ComplianceSharedAreasSwitchService} from '../../services/compliance-shared-areas-switch.service';
import {ComplianceAreaTypesPanelComponent} from '../area-types-panel/area-types-panel.component';
import {ComplianceLocationsTreeComponent} from '../locations-tree/locations-tree.component';
import {COMPLIANCE_MODULE_URL, ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';
import {SHARED_AREAS_SETTINGS_PATH} from '../settings-page/settings-page.path';

/** The tabs of "Områder": the customer's types, or the places of one property. */
export type ComplianceAreasTab = 'types' | 'places';

/**
 * "Områder": "Typer (hele kunden)" (the customer's area types) and "Steder på ejendommen" (the area tree of the chosen
 * property). The tab and the property come from the query parameters `tab` and `propertyId`, and a change is written
 * back. The page provides ComplianceAreaTypesService, so the tree shows types here only.
 */
@Component({
  selector: 'app-compliance-areas-page',
  imports: [FormsModule, MatCard, TranslatePipe, ComplianceModuleTabsComponent, ComplianceAreaTypesPanelComponent,
    ComplianceLocationsTreeComponent],
  providers: [ComplianceAreaTypesService],
  templateUrl: './areas-page.component.html',
})
export class ComplianceAreasPageComponent implements OnInit {
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private propertiesService = inject(BackendConfigurationPnPropertiesService);
  private sharedAreasSwitch = inject(ComplianceSharedAreasSwitchService);

  readonly tabs: {tab: ComplianceAreasTab; id: string; label: string}[] = [
    {tab: 'types', id: 'complianceAreasTabTypes', label: 'Compliance module: Types (whole customer)'},
    {tab: 'places', id: 'complianceAreasTabPlaces', label: 'Compliance module: Places on the property'},
  ];

  tab: ComplianceAreasTab = 'types';
  properties: CommonDictionaryModel[] = [];
  /** Set once the properties are read, so the tree reads one property only. */
  propertyId: number | null = null;
  /** The properties are read (or failed to be): an empty list is then worth saying. */
  propertiesLoaded = false;
  propertiesFailed = false;
  /** The shared areas switch is on, as read once: a failed read counts as off (the tree then never asks). */
  sharedAreasOn = false;

  ngOnInit(): void {
    const params = this.route.snapshot.queryParamMap;
    this.tab = params.get('tab') === 'places' ? 'places' : 'types';
    const wanted = Number(params.get('propertyId'));
    this.sharedAreasSwitch.get().subscribe({
      next: result => (this.sharedAreasOn = !!result?.success && result.model?.enabled === true),
      error: () => (this.sharedAreasOn = false),
    });
    this.propertiesService.getAllPropertiesDictionary().subscribe({
      next: result => {
        this.propertiesFailed = !result?.success;
        this.properties = result?.success ? result.model ?? [] : [];
        // The given property, or the first one when none (or an unknown one) is given.
        this.propertyId = this.properties.find(p => p.id === wanted)?.id ?? this.properties[0]?.id ?? null;
        this.propertiesLoaded = true;
      },
      error: () => {
        this.propertiesFailed = true;
        this.propertiesLoaded = true;
      },
    });
  }

  selectTab(tab: ComplianceAreasTab): void {
    if (tab !== this.tab) {
      this.tab = tab;
      this.writeBack();
    }
  }

  onPropertyChange(propertyId: number | string): void {
    this.propertyId = Number(propertyId);
    this.writeBack();
  }

  /** "Fælles områder": the shared areas switch (no module tab of its own). */
  openSharedAreasSettings(): void {
    this.router.navigate([`${COMPLIANCE_MODULE_URL}/${SHARED_AREAS_SETTINGS_PATH}`]);
  }

  private writeBack(): void {
    this.router.navigate([], {queryParams: {propertyId: this.propertyId, tab: this.tab}, replaceUrl: true});
  }
}
