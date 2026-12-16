import {describe, it, expect, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {NO_ERRORS_SCHEMA, SimpleChange} from '@angular/core';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule} from '@ngx-translate/core';
import {Observable, of, throwError} from 'rxjs';
import {BackendConfigurationPnContactVerificationService} from '../../../../services';
import {WorkerContactVerificationComponent} from './worker-contact-verification.component';
import {contactKey, contactRefusalMessage, sameEmail, samePhone, typedPhoneAsE164} from './contact-message';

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
    Object.assign(component, {channel: 'sms', contactKey: EMAIL, target: PHONE, targetValid: true, confirmed: false}, inputs);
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

  /** Inputs through setInput, so ngOnChanges runs as it does in the dialog. */
  function renderWithInputs(inputs: Record<string, unknown>): void {
    render();
    for (const [name, value] of Object.entries(inputs)) {
      fixture.componentRef.setInput(name, value);
    }
    fixture.detectChanges();
  }

  it('an open code (pending): "Send again", and the code field at once for the number in the field', () => {
    renderWithInputs({pending: true});
    expect(text('#contactSendBtn-sms')).toContain('Send again');
    expect(text('#contactSendBtn-sms')).not.toContain('Send code');
    expect((find('#contactSendBtn-sms') as HTMLButtonElement).disabled).toBe(false);
    expect(find('#contactCode-sms')).not.toBeNull();
    expect(find('#contactNotConfirmedChip-sms')).toBeNull();
    typeCode('482913');
    find('#contactConfirmBtn-sms')!.click();
    expect(confirm).toHaveBeenCalledWith(EMAIL, 'sms', PHONE, '482913');
  });

  it('pending, but the number is edited: the open code is dropped and the label is "Send code" again', () => {
    renderWithInputs({pending: true});
    setTarget('+4587654321');
    expect(find('#contactCode-sms')).toBeNull();
    expect(text('#contactSendBtn-sms')).toContain('Send code');
  });

  it('e-mail pending, but the block is for an unsaved address: no code field', () => {
    render({channel: 'email', target: 'jane.new@example.org'});
    fixture.componentRef.setInput('needsSave', true);
    fixture.componentRef.setInput('pending', true);
    fixture.detectChanges();
    expect(find('#contactCode-email')).toBeNull();
    expect(text('#contactSendBtn-email')).toContain('Send confirmation');
  });

  it('pending on a confirmed value shows no code field', () => {
    renderWithInputs({pending: true, confirmed: true});
    expect(find('#contactCode-sms')).toBeNull();
  });

  it('after a send, once the countdown is over, the button says "Send again"', () => {
    vi.useFakeTimers();
    render();
    find('#contactSendBtn-sms')!.click();
    fixture.detectChanges();
    vi.advanceTimersByTime(60000);
    expect(component.resendIn).toBe(0);
    expect(component.sendLabel).toBe('Send again');
  });

  it('not linked: the hint in place of the chip and the buttons', () => {
    renderWithInputs({notLinked: true});
    expect(text('#contactNotLinked-sms')).toBe('Not connected to my.microting.com');
    expect(find('#contactSendBtn-sms')).toBeNull();
    expect(find('#contactNotConfirmedChip-sms')).toBeNull();
    expect(find('#contactCode-sms')).toBeNull();
  });

  it('sends with the contact key of a phone-only worker', () => {
    render({contactKey: '004520000001', target: '+4520000001'});
    find('#contactSendBtn-sms')!.click();
    expect(sendCode).toHaveBeenCalledWith('004520000001', 'sms', '+4520000001');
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

  it('contactKey: the saved e-mail, else the number as "00" + E.164 digits (a "+" would arrive as a space)', () => {
    expect(contactKey(' jane.doe@example.org ', '20000001')).toBe('jane.doe@example.org');
    expect(contactKey('', '20 00 00 01')).toBe('004520000001');
    expect(contactKey(null, '+45 20 00 00 01')).toBe('004520000001');
    expect(contactKey('', '004520000001')).toBe('004520000001');
    expect(contactKey('', '+46701234567')).toBe('0046701234567');
    expect(contactKey('', '')).toBe('');
    expect(contactKey(undefined, '1234')).toBe('');
    expect(contactKey('', '20000001')).not.toContain('+');
  });

  it('compares e-mails without case and surrounding spaces', () => {
    expect(sameEmail(' Jane.Doe@Example.org ', 'jane.doe@example.org')).toBe(true);
    expect(sameEmail('jane.doe@example.org', 'john.doe@example.org')).toBe(false);
  });
});
