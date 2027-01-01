/** A live Logbook template in Program's "Logbøger" rail (GET logbooks). */
export interface LogbookListItemModel {
  templateId: number;
  name: string;
  /** The live properties the logbook is placed on ("på N ejendomme"). */
  propertyCount: number;
  entryCount: number;
}

/** One live property in the placements dialog (GET/PUT logbooks/{templateId}/placements). */
export interface LogbookPlacementModel {
  propertyId: number;
  propertyName: string;
  placed: boolean;
  /** The logbook's registrations on the property; they stay in Status when the placement is removed. */
  entryCount: number;
}

/** PUT logbooks/{templateId}/placements: the ticked properties; every other placement is removed. */
export interface LogbookPlacementsUpdateModel {
  propertyIds: number[];
}

/** A logbook pack on Status (GET control-status/logbooks): the period's submitted entries on live properties. */
export interface LogbookStatusRowModel {
  templateId: number;
  name: string;
  /** Live placements on live properties, now. */
  propertyCount: number;
  entryCount: number;
  /** The entries with at least one deviation (a follow-up hit). */
  deviationCount: number;
  /** The distinct follow-ups of the period's entries that are open now. */
  openFollowUps: number;
}

/** LogbookEntryStatus.cs: "Registreret" or "Opfølgning åben". */
export type LogbookEntryStatus = 'registered' | 'followUpOpen';

/** One submitted entry of a pack (GET control-status/logbooks/{templateId}/entries), newest first. */
export interface LogbookStatusEntryModel {
  entryId: number;
  /** Copenhagen time. */
  submittedAt: string | Date;
  propertyId: number;
  propertyName: string;
  workerInitials: string | null;
  followUpTaskIds: number[];
  openFollowUpTaskIds: number[];
  status: LogbookEntryStatus;
  comment: string | null;
  answers: LogbookEntryAnswerModel[];
  /** The free photos ("Tilføj kommentar eller billede"), oldest first; absent from a server before LB-G5. */
  photos?: LogbookEntryPhotoModel[];
}

/** A free photo of an entry, by its get-image names; both null when the upload has no stored file. */
export interface LogbookEntryPhotoModel {
  uploadedDataId: number;
  fileName: string | null;
  thumbnailFileName: string | null;
}

/** An answered field, as text ("✔" for a ticked box). */
export interface LogbookEntryAnswerModel {
  fieldId: number;
  label: string;
  value: string;
  /** A rule made a follow-up for this field. */
  deviation: boolean;
}
