import {Component, OnInit, inject} from '@angular/core';
import {MatCard} from '@angular/material/card';
import {ActivatedRoute, Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {ComplianceAreaTypesService} from '../../services/compliance-area-types.service';
import {ComplianceAreaTypesPanelComponent} from '../area-types-panel/area-types-panel.component';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';
import {PROPERTY_CARD_EDIT_PLACES_PARAMS} from '../property-card-page/property-card-page.component';

/**
 * "Ejendomme › Områder": the customer's list of stables, rooms and outdoor areas only (GAP-omraader A, as Skallen).
 * The places of one property are edited on its property card ("Stalde og områder" › "Redigér steder"). An old link
 * to the former "Steder på ejendommen" view (`?tab=places&propertyId=n`) is sent on to that property's card.
 */
@Component({
  selector: 'app-compliance-areas-page',
  imports: [MatCard, TranslatePipe, CompliancePageTitleComponent, ComplianceAreaTypesPanelComponent],
  providers: [ComplianceAreaTypesService],
  templateUrl: './areas-page.component.html',
})
export class ComplianceAreasPageComponent implements OnInit {
  private route = inject(ActivatedRoute);
  private router = inject(Router);

  ngOnInit(): void {
    const params = this.route.snapshot.queryParamMap;
    const propertyId = Number(params.get('propertyId'));
    if (params.get('tab') === 'places' && Number.isInteger(propertyId) && propertyId > 0) {
      this.router.navigate([COMPLIANCE_MODULE_URL, 'properties', propertyId],
        {queryParams: PROPERTY_CARD_EDIT_PLACES_PARAMS, replaceUrl: true});
    }
  }
}
