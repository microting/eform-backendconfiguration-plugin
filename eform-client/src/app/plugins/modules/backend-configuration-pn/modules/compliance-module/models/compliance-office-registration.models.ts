/**
 * "Udfør fra kontoret" (p4s4): mirrors Infrastructure/Models/ComplianceOfficeRegistration/OfficeRegistrationModels.cs.
 * Dates arrive as text or as the Date the interceptor made (see serverDate).
 */

/** What the dialog needs to register one round. */
export interface OfficeRegistrationFormModel {
  complianceId: number;
  propertyId: number;
  propertyName: string;
  controlName: string;
  /** The round's deadline (the day it is planned for). */
  plannedDate: string | Date;
  /** The worker who did this control most often, while still a worker on the property. */
  defaultWorkerSiteId: number | null;
  /** The property's live workers, by name. */
  workers: OfficeRegistrationWorkerModel[];
  /** The round's fields as the app shows them. */
  fields: OfficeRegistrationFieldModel[];
  /** The office has already registered the round. */
  alreadyRegistered: boolean;
}

export interface OfficeRegistrationWorkerModel {
  siteId: number;
  name: string;
}

/** One field of the round. `fieldType` is the SDK's name ("Number", "CheckBox", "Picture", ...). */
export interface OfficeRegistrationFieldModel {
  fieldId: number;
  label: string;
  description: string | null;
  fieldType: string;
  required: boolean;
  /** False for a field the office cannot answer (a Picture: the photo is taken in the app). */
  officeCanFill: boolean;
  options: OfficeRegistrationOptionModel[];
  unit: string | null;
  /** Invariant, as the template stores it ("2.5"). */
  minValue: string | null;
  maxValue: string | null;
  decimals: number | null;
}

export interface OfficeRegistrationOptionModel {
  key: string;
  text: string;
}

/** The body of the registration. */
export interface OfficeRegistrationModel {
  /** "Udført af": a live site that works on the property. */
  siteId: number;
  /** "Udført dato" as "yyyy-MM-dd": the server refuses a time or an offset, and a date after today. */
  doneDate: string;
  /** Optional, at most 1000 characters. */
  note: string | null;
  answers: OfficeRegistrationAnswerModel[];
}

/**
 * One field's answer in the app's format: Number as typed ("2,5" is read as 2.5), CheckBox "checked"/"unchecked",
 * SingleSelect an option key, MultiSelect keys joined by "|", Date "yyyy-MM-dd".
 */
export interface OfficeRegistrationAnswerModel {
  fieldId: number;
  value: string | null;
  /** "Afvigelse": the deviation note is then required. */
  deviation: boolean;
  deviationNote: string | null;
}

export interface OfficeRegistrationResultModel {
  caseId: number;
  /** The Adhoc follow-ups of the round's deviations. */
  followUpTaskIds: number[];
  /** The round had been registered already; nothing was registered again. */
  alreadyRegistered: boolean;
  /** Server texts: the round is registered, but something after it was not (shown as sent). */
  warnings: string[];
}

/** The width of a note (OfficeAnswerValidator.NoteMaxLength). */
export const OFFICE_NOTE_MAX_LENGTH = 1000;

/** A number as the server reads it: an optional sign, digits and one decimal point or comma ("2,5", "-3", ".5"). */
export function isOfficeNumber(value: string): boolean {
  return /^[+-]?(\d+[.,]?\d*|[.,]\d+)$/.test(value.trim());
}
