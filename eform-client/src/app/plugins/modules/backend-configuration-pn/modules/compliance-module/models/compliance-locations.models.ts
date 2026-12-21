/**
 * TypeScript mirrors of the shared places API (Infrastructure/Models/ComplianceLocations/PropertyLocationModels.cs),
 * camelCase as the host serialises them. Enums travel as their numbers.
 */

/** Microting.EformBackendConfigurationBase PropertyLocationKind. */
export enum PropertyLocationKind {
  Stable = 1,
  Room = 2,
  Outdoor = 3,
}

/** Microting.EformBackendConfigurationBase LocationModule. */
export enum LocationModule {
  Compliance = 1,
  TailBite = 2,
  Chemicals = 3,
  Board = 4,
  Adhoc = 5,
  TankTasks = 6,
}

/** One place of a property's tree as "Compliance (ny)" sees it, with its live Compliance places below. */
export interface PropertyLocationModel {
  id: number;
  parentId: number | null;
  kind: PropertyLocationKind;
  name: string;
  sortOrder: number;
  modules: LocationModule[];
  /** The modules the area may be used in (Halebid-only areas included). Absent from older servers. */
  allowedModules?: LocationModule[];
  /** Controls on this place (not below it) that are not closed. */
  liveControlCount: number;
  children: PropertyLocationModel[];
}

export interface PropertyLocationCreateModel {
  parentId: number | null;
  kind: PropertyLocationKind;
  name: string;
}

export interface PropertyLocationUpdateModel {
  parentId: number | null;
  name: string;
  sortOrder: number;
}
