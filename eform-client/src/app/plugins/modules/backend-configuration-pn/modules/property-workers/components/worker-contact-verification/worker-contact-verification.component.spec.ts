import {describe, it, expect, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {NO_ERRORS_SCHEMA, SimpleChange} from '@angular/core';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule} from '@ngx-translate/core';
import {Observable, of, throwError} from 'rxjs';
import {BackendConfigurationPnContactVerificationService} from '../../../../services';
import {WorkerContactVerificationComponent} from './worker-contact-verification.component';
import {contactRefusalMessage, sameEmail, samePhone, typedPhoneAsE164} from './contact-message';

const EMAIL = 'jane.doe@example.org';
const PHONE = '+4512345678';

describe('WorkerContactVerificationComponent', () => {
  let fixture: ComponentFixture<WorkerContactVerificationComponent>;
  let component: WorkerContactVerificationComponent;
  let sendCode: Mock;
  let confirm: Mock;
  let confirmed: string[];
  const find = (selector: string): HTMLElement | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string): string => (find(selector)?.textContent ?? '').trim();

  function render(inputs: Partial<WorkerContactVerificationComponent> = {}, {
    send = of({success: true, message: 'Success', model: {sent: true, resendInSeconds: 60}}) as Observable<unknown>,
    conf = of({success: true, message: 'Success', model: {confirmed: true}}) as Observable<unknown>,
  } = {}): void {
    sendCode = vi.fn().mockReturnValue(send);
    confirm = vi.fn().mockReturnValue(conf);
    confirmed = [];
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [WorkerContactVerificationComponent, TranslateModule.forRoot()],
      providers: [{provide: BackendConfigurationPnContactVerificationService, useValue: {sendCode, confirm}}],
      schemas: [NO_ERRORS_SCHEMA],
    });
    fixture = TestBed.createComponent(WorkerContactVerificationComponent);
    component = fixture.componentInstance;
    Object.assign(component, {channel: 'sms', email: EMAIL, target: PHONE, targetValid: true, confirmed: false}, inputs);
    component.confirmedTarget.subscribe(t => confirmed.push(t));
    fixture.detectChanges();
  }

  function setTarget(value: string): void {
    const previous = component.target;
    component.target = value;
    component.ngOnChanges({target: new SimpleChange(previous, value, false)});
    fixture.detectChanges();
  }

  function typeCode(code: string): void {
    component.code.setValue(code);
    fixture.detectChanges();
  }

  afterEach(() => {
    fixture?.destroy();
    vi.useRealTimers();
  });

  it('not confirmed: shows "Not confirmed" and an enabled "Send code"', () => {
    render();
    expect(text('#contactNotConfirmedChip-sms')).toBe('Not confirmed');
    expect(text('#contactSendBtn-sms')).toContain('Send code');
    expect((find('#contactSendBtn-sms') as HTMLButtonElement).disabled).toBe(false);
    expect(find('#contactCode-sms')).toBeNull();
  });

  it('sends the code to the number currently in the field, for the saved e-mail', () => {
    render({target: ' +4587654321 '});
    find('#contactSendBtn-sms')!.click();
    expect(sendCode).toHaveBeenCalledWith(EMAIL, 'sms', '+4587654321');
  });

  it('after sending: the code field, the read-aloud helper and a disabled resend countdown', () => {
    vi.useFakeTimers();
    render();
    find('#contactSendBtn-sms')!.click();
    fixture.detectChanges();
    expect(find('#contactCode-sms')).not.toBeNull();
    expect(text('#contactReadAloud-sms')).toBe('Ask the employee to read the code aloud.');
    expect(text('mat-label')).toBe('Code from SMS');
    expect(text('#contactSendBtn-sms')).toContain('Send again in {{seconds}} s');
    expect(component.resendIn).toBe(60);
    expect((find('#contactSendBtn-sms') as HTMLButtonElement).disabled).toBe(true);
    vi.advanceTimersByTime(60000);
    expect(component.resendIn).toBe(0);
    expect(component.canSend).toBe(true);
  });

  it('confirm sends the typed code for the number it went to and reports that number', () => {
    render();
    find('#contactSendBtn-sms')!.click();
    fixture.detectChanges();
    expect((find('#contactConfirmBtn-sms') as HTMLButtonElement).disabled).toBe(true);
    typeCode('482913');
    find('#contactConfirmBtn-sms')!.click();
    expect(confirm).toHaveBeenCalledWith(EMAIL, 'sms', PHONE, '482913');
    expect(confirmed).toEqual([PHONE]);
    fixture.detectChanges();
    expect(find('#contactCode-sms')).toBeNull();
  });

  it('confirmed: the "Confirmed" chip, no send button, and the re-confirm helper', () => {
    render({confirmed: true});
    expect(text('#contactConfirmedChip-sms')).toContain('Confirmed');
    expect(find('#contactSendBtn-sms')).toBeNull();
    expect(text('#contactChangeHint-sms')).toBe('If you change the number, it must be confirmed again.');
  });

  it('a wrong code shows the tries left and keeps the code field', () => {
    render({}, {conf: of({success: false, message: 'ContactCodeWrong', model: {confirmed: false, triesLeft: 4}})});
    find('#contactSendBtn-sms')!.click();
    typeCode('111111');
    find('#contactConfirmBtn-sms')!.click();
    fixture.detectChanges();
    expect(component.message).toEqual({key: 'Wrong code. {{triesLeft}} tries left.', params: {triesLeft: 4}});
    expect(find('#contactMessage-sms')).not.toBeNull();
    expect(find('#contactCode-sms')).not.toBeNull();
    expect(confirmed).toEqual([]);
  });

  it('"too soon" starts the countdown with the server\'s seconds', () => {
    render({}, {send: of({success: false, message: 'ContactTooSoon', model: {sent: false, resendInSeconds: 42}})});
    find('#contactSendBtn-sms')!.click();
    expect(component.message).toEqual({key: 'Wait {{seconds}} s before sending again.', params: {seconds: 42}});
    expect(component.resendIn).toBe(42);
    expect(component.codeSentTo).toBeNull();
  });

  it('an HTTP error is the generic message and frees the buttons', () => {
    render({}, {send: throwError(() => new Error('500'))});
    find('#contactSendBtn-sms')!.click();
    expect(component.message).toEqual({key: 'That did not work. Try again later.'});
    expect(component.busy).toBe(false);
  });

  it('editing the number drops the open code', () => {
    render();
    find('#contactSendBtn-sms')!.click();
    fixture.detectChanges();
    setTarget('+4587654321');
    expect(component.codeSentTo).toBeNull();
    expect(component.resendIn).toBe(0);
    expect(find('#contactCode-sms')).toBeNull();
  });

  it('cannot send an empty or invalid number', () => {
    render({target: ''});
    expect((find('#contactSendBtn-sms') as HTMLButtonElement).disabled).toBe(true);
    render({targetValid: false});
    expect((find('#contactSendBtn-sms') as HTMLButtonElement).disabled).toBe(true);
  });

  it('e-mail: "Send confirmation", and "Code from e-mail" after sending', () => {
    render({channel: 'email', target: EMAIL});
    expect(text('#contactSendBtn-email')).toContain('Send confirmation');
    find('#contactSendBtn-email')!.click();
    fixture.detectChanges();
    expect(sendCode).toHaveBeenCalledWith(EMAIL, 'email', EMAIL);
    expect(text('mat-label')).toBe('Code from e-mail');
  });

  it('e-mail: an unsaved address cannot be sent and says to save first', () => {
    render({channel: 'email', target: 'new.address@example.org', needsSave: true});
    expect((find('#contactSendBtn-email') as HTMLButtonElement).disabled).toBe(true);
    expect(text('#contactNeedsSave-email')).toBe('Save the employee first.');
  });
});

describe('contactRefusalMessage', () => {
  it.each([
    ['ContactTooSoon', {resendInSeconds: 30}, {key: 'Wait {{seconds}} s before sending again.', params: {seconds: 30}}],
    ['ContactLimit', null, {key: 'Too many codes today. Try again tomorrow.'}],
    ['ContactCodeWrong', {triesLeft: 2}, {key: 'Wrong code. {{triesLeft}} tries left.', params: {triesLeft: 2}}],
    ['ContactCodeExpired', null, {key: 'The code has expired. Send a new one.'}],
    ['ContactPhoneInUse', null, {key: 'The number is already confirmed on another user'}],
    ['ContactDisabled', null, {key: 'Confirmation is not switched on yet.'}],
    ['ContactInvalidTarget', null, {key: 'That did not work. Try again later.'}],
    ['ContactSendFailed', null, {key: 'That did not work. Try again later.'}],
    ['ContactNotLinked', null, {key: 'That did not work. Try again later.'}],
    [undefined, null, {key: 'That did not work. Try again later.'}],
  ])('%s', (reason, model, expected) => {
    expect(contactRefusalMessage(reason as string | undefined, model)).toEqual(expected);
  });
});

describe('samePhone / sameEmail', () => {
  it('matches a Danish number typed without country code to its E.164 form', () => {
    expect(samePhone('12345678', '+4512345678')).toBe(true);
    expect(samePhone('+45 12 34 56 78', '+4512345678')).toBe(true);
    expect(samePhone('004512345678', '+4512345678')).toBe(true);
    expect(samePhone('87654321', '+4512345678')).toBe(false);
    expect(samePhone('', '+4512345678')).toBe(false);
    expect(samePhone('12345678', null)).toBe(false);
  });

  it('a local number reads as +45 only, so it never matches the same digits in another country', () => {
    expect(samePhone('12345678', '+4912345678')).toBe(false);
    expect(samePhone('912345678', '+4912345678')).toBe(false);
    expect(samePhone('+4912345678', '+4912345678')).toBe(true);
    expect(samePhone('004912345678', '+4912345678')).toBe(true);
    expect(samePhone('+4512345678', '+4912345678')).toBe(false);
    expect(samePhone('5512345678', '+4555123456')).toBe(false);
  });

  it('reads the typed number as E.164 like the portal', () => {
    expect(typedPhoneAsE164('12 34 56 78')).toBe('+4512345678');
    expect(typedPhoneAsE164('+49 30 1234567')).toBe('+49301234567');
    expect(typedPhoneAsE164('0046701234567')).toBe('+46701234567');
    expect(typedPhoneAsE164('1234567')).toBeNull();
    expect(typedPhoneAsE164('')).toBeNull();
  });

  it('compares e-mails without case and surrounding spaces', () => {
    expect(sameEmail(' Jane.Doe@Example.org ', 'jane.doe@example.org')).toBe(true);
    expect(sameEmail('jane.doe@example.org', 'john.doe@example.org')).toBe(false);
  });
});
