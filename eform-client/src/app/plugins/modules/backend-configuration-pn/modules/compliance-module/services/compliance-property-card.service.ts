import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  PropertyCardClosedAreaModel,
  PropertyCardControlsModel,
  PropertyCardModel,
} from '../models/compliance-property-card.models';
import {ComplianceLocationsMethods} from './compliance-locations.service';

/**
 * The property card (R6): its own reads (CompliancePropertyCardController.cs) and R3's "Afslut" and "Genåbn"
 * (SharedLocationClosingController.cs). Admin only; 404 while the module is off.
 */
@Injectable({providedIn: 'root'})
export class CompliancePropertyCardService {
  private apiBaseService = inject(ApiBaseService);

  private card(propertyId: number): string {
    return `${ComplianceLocationsMethods.Properties}/${propertyId}/card`;
  }

  get(propertyId: number): Observable<OperationDataResult<PropertyCardModel>> {
    return this.apiBaseService.get(this.card(propertyId));
  }

  closedAreas(propertyId: number): Observable<OperationDataResult<PropertyCardClosedAreaModel[]>> {
    return this.apiBaseService.get(`${this.card(propertyId)}/closed-areas`);
  }

  controls(propertyId: number): Observable<OperationDataResult<PropertyCardControlsModel>> {
    return this.apiBaseService.get(`${this.card(propertyId)}/controls`);
  }

  /** "Afslut": the area and its open subtree. 409 while they have live controls, unless closeControls. */
  close(locationId: number, closeControls: boolean): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceLocationsMethods.SharedLocations}/${locationId}/close`,
      {closeControls});
  }

  /** "Genåbn": the area and the areas closed with it. */
  reopen(locationId: number): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceLocationsMethods.SharedLocations}/${locationId}/reopen`, {});
  }
}
