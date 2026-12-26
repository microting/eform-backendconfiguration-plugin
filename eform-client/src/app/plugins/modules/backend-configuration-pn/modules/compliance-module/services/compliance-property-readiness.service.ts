import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {PropertyReadinessModel} from '../models/compliance-property-readiness.models';
import {ComplianceLocationsMethods} from './compliance-locations.service';

/** "Klar til drift" on the property card (N5, CompliancePropertyReadinessController.cs). Admin only; 404 while off. */
@Injectable({providedIn: 'root'})
export class CompliancePropertyReadinessService {
  private apiBaseService = inject(ApiBaseService);

  get(propertyId: number): Observable<OperationDataResult<PropertyReadinessModel>> {
    return this.apiBaseService.get(`${ComplianceLocationsMethods.Properties}/${propertyId}/readiness`);
  }
}
