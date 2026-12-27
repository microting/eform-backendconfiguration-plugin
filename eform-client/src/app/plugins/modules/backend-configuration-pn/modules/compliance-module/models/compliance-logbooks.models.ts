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
