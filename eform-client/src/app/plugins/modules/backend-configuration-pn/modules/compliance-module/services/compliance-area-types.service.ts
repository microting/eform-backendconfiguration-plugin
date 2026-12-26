import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  AreaTypeCreateModel,
  AreaTypeModel,
  AreaTypeUpdateModel,
  AreaTypeUsageModel,
} from '../models/compliance-area-types.models';
import {ComplianceLocationsMethods} from './compliance-locations.service';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of AreaTypesController.cs. */
export const ComplianceAreaTypesMethods = {
  AreaTypes: `${COMPLIANCE_API_ROOT}/area-types`,
};

/**
 * The customer's area types (admin only; 404 while the module is off). A refusal answers 200 with success false.
 * Not provided in root: the page that shows types provides it, and the area tree shows types only where it is.
 */
@Injectable()
export class ComplianceAreaTypesService {
  private apiBaseService = inject(ApiBaseService);

  /** Every type that is not removed, live and closed. */
  list(): Observable<OperationDataResult<AreaTypeModel[]>> {
    return this.apiBaseService.get(ComplianceAreaTypesMethods.AreaTypes);
  }

  /** "n navne · Bruges på n ejendomme". */
  usage(): Observable<OperationDataResult<AreaTypeUsageModel>> {
    return this.apiBaseService.get(`${ComplianceAreaTypesMethods.AreaTypes}/usage`);
  }

  create(model: AreaTypeCreateModel): Observable<OperationDataResult<number>> {
    return this.apiBaseService.post(ComplianceAreaTypesMethods.AreaTypes, model);
  }

  update(id: number, model: AreaTypeUpdateModel): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceAreaTypesMethods.AreaTypes}/${id}`, model);
  }

  /** "Afslut": the type stays on its areas but cannot be chosen. */
  close(id: number): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceAreaTypesMethods.AreaTypes}/${id}/close`, {});
  }

  reopen(id: number): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceAreaTypesMethods.AreaTypes}/${id}/reopen`, {});
  }

  /** Refused while a live area has the type. */
  delete(id: number): Observable<OperationResult> {
    return this.apiBaseService.delete(`${ComplianceAreaTypesMethods.AreaTypes}/${id}`);
  }

  /** Gives a shared area a type, or none (null); its modules, name and place stay as they are. */
  setLocationType(locationId: number, areaTypeId: number | null): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceLocationsMethods.SharedLocations}/${locationId}/type`, {areaTypeId});
  }
}
