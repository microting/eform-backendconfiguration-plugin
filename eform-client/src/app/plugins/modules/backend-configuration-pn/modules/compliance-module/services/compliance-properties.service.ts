import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  CvrLookupResultModel,
  PropertyOverviewModel,
  PropertyOverviewRequest,
  PropertySaveModel,
  PropertySaveResultModel,
  PropertyUsageModel,
} from '../models/compliance-properties.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of CompliancePropertiesController.cs. */
export const CompliancePropertiesMethods = {
  Properties: `${COMPLIANCE_API_ROOT}/properties`,
  CvrLookup: `${COMPLIANCE_API_ROOT}/cvr-lookup`,
};

/**
 * The new Ejendomme view (R7; admin only, 404 while the module is off). A refusal answers 200 with success false and
 * a localised message.
 */
@Injectable({providedIn: 'root'})
export class CompliancePropertiesService {
  private apiBaseService = inject(ApiBaseService);

  /** The overview. Empty filters are left out of the query. */
  list(request: PropertyOverviewRequest): Observable<OperationDataResult<PropertyOverviewModel>> {
    const params: Record<string, string> = {};
    const search = request.search?.trim();
    if (search) {
      params.search = search;
    }
    const zip = request.zip?.trim();
    if (zip) {
      params.zip = zip;
    }
    return this.apiBaseService.get(CompliancePropertiesMethods.Properties, params);
  }

  /** "Opret ejendom". */
  create(model: PropertySaveModel): Observable<OperationDataResult<PropertySaveResultModel>> {
    return this.apiBaseService.post(CompliancePropertiesMethods.Properties, model);
  }

  /** "Gem" in Redigér ejendom. */
  update(id: number, model: PropertySaveModel): Observable<OperationResult> {
    return this.apiBaseService.put(`${CompliancePropertiesMethods.Properties}/${id}`, model);
  }

  /** "Slet ejendom": what uses the property; the button stays off while anything does. */
  usage(id: number): Observable<OperationDataResult<PropertyUsageModel>> {
    return this.apiBaseService.get(`${CompliancePropertiesMethods.Properties}/${id}/usage`);
  }

  /** "Slet ejendom": a soft delete, refused while anything uses the property. */
  delete(id: number): Observable<OperationResult> {
    return this.apiBaseService.delete(`${CompliancePropertiesMethods.Properties}/${id}`);
  }

  /**
   * The owner of a CVR number, best effort: `ownerName` is null when the register did not answer. No toast: a failed
   * lookup only means no prefill.
   */
  cvrLookup(cvr: string): Observable<OperationDataResult<CvrLookupResultModel>> {
    return this.apiBaseService.getNoToast(`${CompliancePropertiesMethods.CvrLookup}/${encodeURIComponent(cvr.trim())}`);
  }
}
