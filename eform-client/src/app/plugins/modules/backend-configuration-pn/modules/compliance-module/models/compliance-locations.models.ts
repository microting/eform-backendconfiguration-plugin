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
  /** The customer's area type of the area; null when it has none. Absent from older servers. */
  areaTypeId?: number | null;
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
  /** The type to create the area from: the server takes its kind and, without modules, its default modules. */
  areaTypeId?: number;
  /** Absent: the type's defaults, or without a type the parent's modules (at the top, Compliance). */
  modules?: LocationModule[];
}

export interface PropertyLocationUpdateModel {
  parentId: number | null;
  name: string;
  sortOrder: number;
  /**
   * "Omdøb" on "Opgaven '<navn>' omdøbes også for medarbejderne": sent, as true, only when a slurry tank's area is
   * renamed. While the shared areas switch is on the server refuses that rename without it.
   */
  confirmTaskRename?: boolean;
}

/** "+ / − ‹modul›" on several areas of one property (SharedLocationBulkModulesModel). */
export interface SharedLocationBulkModulesModel {
  locationIds: number[];
  module: LocationModule;
  /** True ticks the module, false unticks it. */
  enabled: boolean;
}

/** An area "+ / − ‹modul›" left as it was: the refusal's key(s) and the text to show. */
export interface SharedLocationBulkRefusal {
  locationId: number;
  reason: string;
  message: string;
}

/** What "+ / − ‹modul›" did, per area (SharedLocationBulkModulesResult). */
export interface SharedLocationBulkModulesResult {
  changed: number[];
  unchanged: number[];
  refused: SharedLocationBulkRefusal[];
}
