/** A sentence for the admin: a translation key and its parameters. */
export interface ContactMessage {
  key: string;
  params?: Record<string, number>;
}

/** Fallback wait when the server names none. */
export const DEFAULT_RESEND_SECONDS = 60;

/** Translation keys of the contact-verification copy (da: the approved mockup's Danish). */
export const ContactCopy = {
  SendCode: 'Send code',
  SendConfirmation: 'Send confirmation',
  Confirm: 'Confirm',
  Confirmed: 'Confirmed',
  NotConfirmed: 'Not confirmed',
  SendAgainIn: 'Send again in {{seconds}} s',
  CodeFromSms: 'Code from SMS',
  CodeFromEmail: 'Code from e-mail',
  ReadCodeAloud: 'Ask the employee to read the code aloud.',
  SaveFirst: 'Save the employee first.',
  ChangeNeedsConfirm: 'If you change the number, it must be confirmed again.',
  TooSoon: 'Wait {{seconds}} s before sending again.',
  Limit: 'Too many codes today. Try again tomorrow.',
  CodeWrong: 'Wrong code. {{triesLeft}} tries left.',
  CodeExpired: 'The code has expired. Send a new one.',
  PhoneInUse: 'The number is already confirmed on another user',
  Disabled: 'SMS confirmation is not switched on yet.',
  Failed: 'That did not work. Try again later.',
} as const;

/**
 * The sentence for a refused send or confirm. `reason` is the host's message, which carries the
 * portal's reason code; anything not named here (ContactInvalidTarget, ContactSendFailed,
 * ContactNotLinked, an unknown code or none) is the generic "try again later".
 */
export function contactRefusalMessage(
  reason: string | null | undefined,
  model?: {resendInSeconds?: number | null; triesLeft?: number | null} | null,
): ContactMessage {
  switch (reason) {
    case 'ContactTooSoon':
      return {key: ContactCopy.TooSoon, params: {seconds: model?.resendInSeconds ?? DEFAULT_RESEND_SECONDS}};
    case 'ContactLimit':
      return {key: ContactCopy.Limit};
    case 'ContactCodeWrong':
      return {key: ContactCopy.CodeWrong, params: {triesLeft: model?.triesLeft ?? 0}};
    case 'ContactCodeExpired':
      return {key: ContactCopy.CodeExpired};
    case 'ContactPhoneInUse':
      return {key: ContactCopy.PhoneInUse};
    case 'ContactDisabled':
      return {key: ContactCopy.Disabled};
    default:
      return {key: ContactCopy.Failed};
  }
}

/**
 * The tenant's number (as typed: "12345678", "+45 12 34 56 78", "004512345678") is the
 * portal's E.164 number. Compared on digits; a number without country code matches the
 * portal's when it is its tail, as the portal reads such a number as Danish.
 */
export function samePhone(typed: string | null | undefined, e164: string | null | undefined): boolean {
  const a = (typed ?? '').replace(/\D/g, '');
  const b = (e164 ?? '').replace(/\D/g, '');
  if (a.length < 8 || b.length < 8) {
    return false;
  }
  return a.endsWith(b) || b.endsWith(a);
}

/** Case- and space-insensitive e-mail comparison (the portal normalises the same way). */
export function sameEmail(a: string | null | undefined, b: string | null | undefined): boolean {
  return (a ?? '').trim().toLowerCase() === (b ?? '').trim().toLowerCase();
}
