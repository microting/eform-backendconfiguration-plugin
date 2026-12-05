import {Injectable, inject} from '@angular/core';
import {Observable, forkJoin, of} from 'rxjs';
import {catchError, defaultIfEmpty, map} from 'rxjs/operators';
import {OperationDataResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';

/**
 * The host's admin contact-verification endpoints (eform-angular-frontend
 * ContactVerificationController). A worker is named by the e-mail of its login user.
 * Admin only on the server.
 */
export const BackendConfigurationContactVerificationMethods = {
  Status: 'api/identity/contact/status',
  SendCode: 'api/identity/contact/send-code',
  Confirm: 'api/identity/contact/confirm',
};

export type ContactChannel = 'sms' | 'email';

/** One row of GET api/identity/contact/status, per asked e-mail. */
export interface ContactUserStatusModel {
  email: string;
  userId: number | null;
  /** False: Local mode, or no my.microting.com account; nothing is shown then. */
  available: boolean;
  phone: string | null;
  phoneConfirmed: boolean;
  emailConfirmed: boolean;
}

export interface ContactSendResultModel {
  sent: boolean;
  resendInSeconds?: number | null;
}

export interface ContactConfirmResultModel {
  confirmed: boolean;
  triesLeft?: number | null;
}

/** E-mails per status request, so the query string stays well under the server's request-line limit. */
export const CONTACT_STATUS_BATCH_SIZE = 50;

/**
 * The calls answer through OperationDataResult; a refusal is success:false with the portal's
 * reason (ContactTooSoon, ...) as message. The NoToast variants keep that code out of a toast:
 * the caller shows it as a translated sentence.
 */
@Injectable({
  providedIn: 'root',
})
export class BackendConfigurationPnContactVerificationService {
  private apiBaseService = inject(ApiBaseService);

  /**
   * Status of each e-mail, in batches. A batch that is refused or fails over HTTP (5xx, a host
   * without the endpoint) adds no rows; the other batches still count. The host's error
   * interceptor completes some failed GETs without a value (EMPTY), so each batch defaults to
   * null: forkJoin would otherwise never emit.
   */
  getStatus(emails: string[]): Observable<ContactUserStatusModel[]> {
    const unique = [...new Set(emails.map(e => (e ?? '').trim()).filter(e => e.length > 0))];
    if (unique.length === 0) {
      return of([]);
    }
    const batches: string[][] = [];
    for (let i = 0; i < unique.length; i += CONTACT_STATUS_BATCH_SIZE) {
      batches.push(unique.slice(i, i + CONTACT_STATUS_BATCH_SIZE));
    }
    return forkJoin(batches.map(batch =>
      this.apiBaseService.getNoToast<ContactUserStatusModel[]>(
        BackendConfigurationContactVerificationMethods.Status,
        {emails: batch.join(',')},
      ).pipe(
        catchError(() => of(null)),
        defaultIfEmpty(null),
      ) as Observable<OperationDataResult<ContactUserStatusModel[]> | null>,
    )).pipe(
      map(results => results.flatMap(r => (r?.success && r.model) ? r.model : [])),
    );
  }

  sendCode(email: string, channel: ContactChannel, target: string):
    Observable<OperationDataResult<ContactSendResultModel>> {
    return this.apiBaseService.postNoToast<ContactSendResultModel>(
      BackendConfigurationContactVerificationMethods.SendCode,
      {email, channel, target},
    );
  }

  confirm(email: string, channel: ContactChannel, target: string, code: string):
    Observable<OperationDataResult<ContactConfirmResultModel>> {
    return this.apiBaseService.postNoToast<ContactConfirmResultModel>(
      BackendConfigurationContactVerificationMethods.Confirm,
      {email, channel, target, code},
    );
  }
}
