import {Injectable} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';

/** Minimum Compliance app version per platform for this customer. Empty = no minimum. */
export interface AppVersionPolicyModel {
  minAppVersionAndroid: string;
  minAppVersionIos: string;
  /** True for the tenant's first user only; the PUT refuses everyone else. */
  canEdit: boolean;
}

export type AppVersionPolicyUpdateModel = Omit<AppVersionPolicyModel, 'canEdit'>;

export let BackendConfigurationPnAppVersionPolicyMethods = {
  AppVersionPolicy: 'api/backend-configuration-pn/app-version-policy',
};

@Injectable({
  providedIn: 'root',
})
export class BackendConfigurationPnAppVersionPolicyService {
  constructor(private apiBaseService: ApiBaseService) {}

  /** No toast: a failed read just hides the card. */
  get(): Observable<OperationDataResult<AppVersionPolicyModel>> {
    return this.apiBaseService.getNoToast<AppVersionPolicyModel>(
      BackendConfigurationPnAppVersionPolicyMethods.AppVersionPolicy
    );
  }

  /** Invalid input comes back as success=false with a message (HTTP 200). */
  update(model: AppVersionPolicyUpdateModel): Observable<OperationResult> {
    return this.apiBaseService.putNoToast(BackendConfigurationPnAppVersionPolicyMethods.AppVersionPolicy, model);
  }
}
