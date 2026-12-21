/**
 * TypeScript mirrors of the area types API (Infrastructure/Models/ComplianceLocations/AreaTypeModels.cs), camelCase
 * as the host serialises them. Enums travel as their numbers.
 */
import {LocationModule, PropertyLocationKind} from './compliance-locations.models';

/** One of the customer's area types, live or closed. */
export interface AreaTypeModel {
  id: number;
  name: string;
  kind: PropertyLocationKind;
  /** An eBoard colour (lowercase), only on a stable type; null when none. */
  color: string | null;
  sortOrder: number;
  /** The modules a new area of the type starts with, in enum order. */
  modules: LocationModule[];
  /** Set while the type is closed ("Afslut"): it stays on its areas but cannot be chosen. */
  closedAt: string | null;
  /** The live properties with at least one live area of the type. */
  propertyCount: number;
}

export interface AreaTypeCreateModel {
  name: string;
  kind: PropertyLocationKind;
  color: string | null;
  modules: LocationModule[];
}

/** A type's kind never changes. */
export interface AreaTypeUpdateModel {
  name: string;
  color: string | null;
  modules: LocationModule[];
  sortOrder: number;
}

/** The eBoard colours a stable type may carry (AreaTypeRules.Palette), lowercase. */
export const AREA_TYPE_PALETTE: readonly string[] =
  ['#d04d4d', '#5ba8ff', '#fd9b6b', '#9588fd', '#fff286', '#e6cfff', '#ff88cf', '#bfd8ff'];

/**
 * The modules a type of each kind may carry as defaults: the panel's module columns, a mirror of
 * AreaTypeRules.AllowedDefaults on the server. A new type starts with Compliance only.
 */
export const AREA_TYPE_DEFAULT_MODULES: Readonly<Record<PropertyLocationKind, LocationModule[]>> = {
  [PropertyLocationKind.Stable]: [LocationModule.Compliance, LocationModule.TailBite],
  [PropertyLocationKind.Room]: [LocationModule.Compliance],
  [PropertyLocationKind.Outdoor]: [LocationModule.Compliance],
};
