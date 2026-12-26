import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  LocationModule,
  PropertyLocationCreateModel,
  PropertyLocationModel,
  PropertyLocationUpdateModel,
  SharedLocationBulkModulesModel,
  SharedLocationBulkModulesResult,
} from '../models/compliance-locations.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of ComplianceLocationsController.cs. */
export const ComplianceLocationsMethods = {
  Properties: `${COMPLIANCE_API_ROOT}/properties`,
  Locations: `${COMPLIANCE_API_ROOT}/locations`,
  SharedLocations: `${COMPLIANCE_API_ROOT}/shared-locations`,
};

/** A property's shared places ("Områder") as "Compliance (ny)" uses them (admin only; 404 while the module is off). */
@Injectable({providedIn: 'root'})
export class ComplianceLocationsService {
  private apiBaseService = inject(ApiBaseService);

  getTree(propertyId: number): Observable<OperationDataResult<PropertyLocationModel[]>> {
    return this.apiBaseService.get(`${ComplianceLocationsMethods.Properties}/${propertyId}/locations`);
  }

  create(propertyId: number, model: PropertyLocationCreateModel): Observable<OperationDataResult<number>> {
    return this.apiBaseService.post(`${ComplianceLocationsMethods.Properties}/${propertyId}/locations`, model);
  }

  update(id: number, model: PropertyLocationUpdateModel): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceLocationsMethods.Locations}/${id}`, model);
  }

  /** 409 "Luk kontrollerne på stedet?" while the place has live controls, unless closeControls (which closes them). */
  delete(id: number, closeControls: boolean): Observable<OperationResult> {
    return this.apiBaseService.delete(`${ComplianceLocationsMethods.Locations}/${id}`, {closeControls});
  }

  /** A refusal (Halebid still points at the area, a child still uses the module) answers 200 with success false. */
  setModules(id: number, modules: LocationModule[]): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceLocationsMethods.SharedLocations}/${id}/modules`, {modules});
  }

  /**
   * "+ / − ‹modul›" on several areas of the property: each area through setModules' rules, in its own write; the
   * answer names every refused area and why, and the others are written.
   */
  setModuleOnMany(propertyId: number, model: SharedLocationBulkModulesModel):
    Observable<OperationDataResult<SharedLocationBulkModulesResult>> {
    return this.apiBaseService.put(`${ComplianceLocationsMethods.Properties}/${propertyId}/shared-locations/modules`,
      model);
  }

  /** Names of the property's live slurry tanks that are no outdoor place yet ("Hent gyllebeholdere"). */
  getTankNames(propertyId: number): Observable<OperationDataResult<string[]>> {
    return this.apiBaseService.get(`${ComplianceLocationsMethods.Properties}/${propertyId}/locations/import-tanks`);
  }

  importTanks(propertyId: number, names: string[]): Observable<OperationDataResult<number>> {
    return this.apiBaseService.post(`${ComplianceLocationsMethods.Properties}/${propertyId}/locations/import-tanks`,
      names);
  }
}
