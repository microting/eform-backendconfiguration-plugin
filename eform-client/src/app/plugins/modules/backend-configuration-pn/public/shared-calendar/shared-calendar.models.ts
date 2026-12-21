/**
 * TypeScript mirrors (camelCase) of Infrastructure/Models/ComplianceSharedCalendar/SharedCalendarModel.cs,
 * SharedCalendarRowModel.cs and the request bodies in Services/ComplianceSharedCalendar/SharedCalendarService.cs.
 * Shared by the admin tab "Kalender" and the public page.
 */

/** The state of one round (SharedCalendarEntryModel.Done/Missed/Upcoming). */
export type SharedCalendarEntryState = 'done' | 'missed' | 'upcoming';

/** A property's show-only calendar for a Monday-to-Sunday range (spec section 4); the fields are the allow-list. */
export interface SharedCalendarModel {
  property: string;
  sets: SharedCalendarSetModel[];
  /**
   * When the answer was made, UTC ("2026-12-19T08:14:00Z"). The admin path's date interceptor turns it into a
   * Date; the public page (HttpBackend, no interceptor) gets the text.
   */
  generatedAt: string | Date;
  /** The asked range, "yyyy-MM-dd". */
  from: string;
  to: string;
  entries: SharedCalendarEntryModel[];
}

/** A control set of the answer; `key` is local to the answer, not a database id. */
export interface SharedCalendarSetModel {
  key: number;
  name: string;
}

/** One round of a control on its calendar date. */
export interface SharedCalendarEntryModel {
  /** "yyyy-MM-dd": the done date of a done round, else its deadline or moved date. */
  date: string;
  /** The `key` of the control's set. */
  set: number;
  /** The template's top-level folder; null when it has none. */
  group: string | null;
  control: string;
  /** The shared place; null for the whole property. */
  place: string | null;
  state: SharedCalendarEntryState;
  /** "yyyy-MM-dd" for a done round, else null. */
  doneOn: string | null;
}

/** A row of the tab "Kalender": a property with a control link. */
export interface SharedCalendarRowModel {
  propertyId: number;
  propertyName: string;
  chr: string | null;
  /** The live sets with a control on the property, locked first, then by name. */
  sets: SharedCalendarSetCountModel[];
  /** The sets the shared calendar shows (the effective sets); each one is in `sets`. */
  shownSetIds: number[];
  /** The live link; null while there is none. */
  link: SharedCalendarLinkModel | null;
}

/** A set of a row: its controls on the property and how many of them run. */
export interface SharedCalendarSetCountModel {
  controlSetId: number;
  name: string;
  isLocked: boolean;
  controlCount: number;
  runningCount: number;
}

/** A property's live share link. */
export interface SharedCalendarLinkModel {
  code: string;
  /** The date interceptor turns it into a Date on the admin path. */
  createdAt: string | Date;
  /** The link's last working day, "yyyy-MM-dd"; null when it does not expire. */
  expiresAt: string | null;
}

/** The body of POST shared-calendars/{propertyId}/link. */
export interface SharedCalendarLinkCreateModel {
  /** "yyyy-MM-dd" or null for a link that does not expire. */
  expiresAt: string | null;
}

/** The body of PUT shared-calendars/{propertyId}/sets: the sets the calendar shows; empty means all sets. */
export interface SharedCalendarSetsModel {
  controlSetIds: number[];
}

/** The range a calendar view asks for, "yyyy-MM-dd", Monday to Sunday. */
export interface SharedCalendarRange {
  from: string;
  to: string;
}
