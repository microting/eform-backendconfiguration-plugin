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
  SendAgain: 'Send again',
  NotLinked: 'Not connected to my.microting.com',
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
  Disabled: 'Confirmation is not switched on yet.',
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
 * The typed number as E.164, the way the portal reads it: "+..." and "00..." carry their own
 * country code; 8 digits without one are Danish (+45). Anything else has no reading (null).
 */
export function typedPhoneAsE164(typed: string | null | undefined): string | null {
  const value = (typed ?? '').trim();
  const digits = value.replace(/\D/g, '');
  if (value.startsWith('+')) {
    return digits.length > 0 ? `+${digits}` : null;
  }
  if (value.startsWith('00')) {
    return digits.length > 2 ? `+${digits.slice(2)}` : null;
  }
  return digits.length === 8 ? `+45${digits}` : null;
}

/**
 * The tenant's number (as typed: "12345678", "+45 12 34 56 78", "004512345678") is the
 * portal's E.164 number. Full E.164 comparison; a local number only ever reads as +45, so it
 * never matches a number in another country (+4912345678).
 */
export function samePhone(typed: string | null | undefined, e164: string | null | undefined): boolean {
  const portalDigits = (e164 ?? '').replace(/\D/g, '');
  const typedE164 = typedPhoneAsE164(typed);
  return portalDigits.length > 0 && typedE164 !== null && typedE164 === `+${portalDigits}`;
}

/**
 * The key that names a worker to the host's contact endpoints: its saved e-mail, or for a
 * phone-only worker its saved number. The number goes as "00" + the E.164 digits, not "+...":
 * a "+" in a query string decodes to a space on the server. The host reads a key without "@" as a
 * phone. "" when the worker has neither.
 */
export function contactKey(email: string | null | undefined, phone: string | null | undefined): string {
  const address = (email ?? '').trim();
  if (address.length > 0) {
    return address;
  }
  const e164 = typedPhoneAsE164(phone);
  return e164 === null ? '' : `00${e164.slice(1)}`;
}

/** A contact key as compared: rows are matched to workers on this, case- and space-insensitively. */
export function normalizeContactKey(key: string | null | undefined): string {
  return (key ?? '').trim().toLowerCase();
}

/** Case- and space-insensitive e-mail comparison (the portal normalises the same way). */
export function sameEmail(a: string | null | undefined, b: string | null | undefined): boolean {
  return (a ?? '').trim().toLowerCase() === (b ?? '').trim().toLowerCase();
}
