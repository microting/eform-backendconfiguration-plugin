import {describe, it, expect, beforeEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {EMPTY, of, throwError} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {
  BackendConfigurationPnContactVerificationService,
  CONTACT_STATUS_BATCH_SIZE,
} from './backend-configuration-pn-contact-verification.service';

/** The host's admin contact endpoints (#1560), called without a toast: the UI words the refusal. */
describe('BackendConfigurationPnContactVerificationService', () => {
  let service: BackendConfigurationPnContactVerificationService;
  let api: Record<string, Mock>;

  beforeEach(() => {
    api = {
      getNoToast: vi.fn((_url: string, params: {emails: string}) => of({
        success: true,
        model: params.emails.split(',').map(email => ({email, available: true})),
      })),
      postNoToast: vi.fn(() => of({success: true, model: {}})),
    };
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({providers: [{provide: ApiBaseService, useValue: api}]});
    service = TestBed.inject(BackendConfigurationPnContactVerificationService);
  });

  it('status: one request with the e-mails comma separated, blanks and duplicates dropped', () => {
    let rows: unknown[] = [];
    service.getStatus(['jane.doe@example.org', ' ', 'jane.doe@example.org', 'john.doe@example.org'])
      .subscribe(r => rows = r);
    expect(api.getNoToast).toHaveBeenCalledTimes(1);
    expect(api.getNoToast).toHaveBeenCalledWith('api/identity/contact/status', {emails: 'jane.doe@example.org,john.doe@example.org'});
    expect(rows).toHaveLength(2);
  });

  it('status: splits a long list into batches and joins the rows', () => {
    const emails = Array.from({length: CONTACT_STATUS_BATCH_SIZE + 3}, (_, i) => `worker${i}@example.org`);
    let rows: unknown[] = [];
    service.getStatus(emails).subscribe(r => rows = r);
    expect(api.getNoToast).toHaveBeenCalledTimes(2);
    expect(rows).toHaveLength(emails.length);
  });

  it('status: no e-mails, no request', () => {
    let rows: unknown[] | undefined;
    service.getStatus([]).subscribe(r => rows = r);
    expect(api.getNoToast).not.toHaveBeenCalled();
    expect(rows).toEqual([]);
  });

  it('status: a refused batch adds no rows', () => {
    api.getNoToast.mockReturnValue(of({success: false, message: 'CentralStatusUnavailable', model: [{email: 'x', available: true}]}));
    let rows: unknown[] = [];
    service.getStatus(['jane.doe@example.org']).subscribe(r => rows = r);
    expect(rows).toEqual([]);
  });

  it('status: a batch that fails over HTTP adds no rows; the other batches still count', () => {
    const emails = Array.from({length: CONTACT_STATUS_BATCH_SIZE + 3}, (_, i) => `worker${i}@example.org`);
    api.getNoToast
      .mockImplementationOnce(() => throwError(() => new Error('500')))
      .mockImplementationOnce((_url: string, params: {emails: string}) => of({
        success: true,
        model: params.emails.split(',').map(email => ({email, available: true})),
      }));
    let rows: unknown[] | undefined;
    let failed = false;
    service.getStatus(emails).subscribe({next: r => rows = r, error: () => failed = true});
    expect(failed).toBe(false);
    expect(rows).toHaveLength(3);
  });

  it('status: a batch the interceptor completes without a value (EMPTY) still lets the rest emit', () => {
    const emails = Array.from({length: CONTACT_STATUS_BATCH_SIZE + 3}, (_, i) => `worker${i}@example.org`);
    api.getNoToast
      .mockImplementationOnce(() => EMPTY)
      .mockImplementationOnce((_url: string, params: {emails: string}) => of({
        success: true,
        model: params.emails.split(',').map(email => ({email, available: true})),
      }));
    let rows: unknown[] | undefined;
    service.getStatus(emails).subscribe(r => rows = r);
    expect(rows).toHaveLength(3);
  });

  it('status: every batch EMPTY still answers with no rows', () => {
    api.getNoToast.mockReturnValue(EMPTY);
    let rows: unknown[] | undefined;
    service.getStatus(['jane.doe@example.org']).subscribe(r => rows = r);
    expect(rows).toEqual([]);
  });

  it('send-code and confirm post the worker e-mail, channel, target (and code)', () => {
    service.sendCode('jane.doe@example.org', 'sms', '+4512345678').subscribe();
    service.confirm('jane.doe@example.org', 'sms', '+4512345678', '482913').subscribe();
    expect(api.postNoToast.mock.calls).toEqual([
      ['api/identity/contact/send-code', {email: 'jane.doe@example.org', channel: 'sms', target: '+4512345678'}],
      ['api/identity/contact/confirm', {email: 'jane.doe@example.org', channel: 'sms', target: '+4512345678', code: '482913'}],
    ]);
  });

  it('a phone-only worker\'s key goes as "00" + E.164 digits, in the query and in the body\'s email field', () => {
    service.getStatus(['004520000001']).subscribe();
    expect(api.getNoToast).toHaveBeenCalledWith('api/identity/contact/status', {emails: '004520000001'});
    service.sendCode('004520000001', 'sms', '+4520000001').subscribe();
    service.confirm('004520000001', 'sms', '+4520000001', '482913').subscribe();
    expect(api.postNoToast.mock.calls).toEqual([
      ['api/identity/contact/send-code', {email: '004520000001', channel: 'sms', target: '+4520000001'}],
      ['api/identity/contact/confirm', {email: '004520000001', channel: 'sms', target: '+4520000001', code: '482913'}],
    ]);
  });
});
