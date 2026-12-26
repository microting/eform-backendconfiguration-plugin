/**
 * TypeScript mirrors of "Brug fælles områder i Adhoc og flydelag" (Infrastructure/Models/ComplianceLocations
 * /SharedAreasSwitchModels.cs), camelCase as the host serialises them. Dates travel as ISO strings.
 */

/** One switch-on: places linked to an existing area, areas made, places that failed. */
export interface SharedAreasSwitchRunModel {
  id: number;
  startedAt: string;
  finishedAt: string | null;
  startedByUserId: number;
  linked: number;
  created: number;
  failed: number;
  errorText: string | null;
}

/** The setting and its latest finished switch-on (null when it never ran). */
export interface SharedAreasSwitchModel {
  enabled: boolean;
  lastRun: SharedAreasSwitchRunModel | null;
}

/** What turning the switch on would do on one property. */
export interface SharedAreasSwitchPreviewModel {
  propertyId: number;
  propertyName: string;
  linked: number;
  created: number;
}

/** Every property that has something to link. */
export interface SharedAreasSwitchPreviewListModel {
  properties: SharedAreasSwitchPreviewModel[];
}
