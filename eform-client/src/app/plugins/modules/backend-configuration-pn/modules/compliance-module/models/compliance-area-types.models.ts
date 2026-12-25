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
 * AreaTypeRules.AllowedDefaults on the server. Compliance comes first and Halebid second (E2); Adhoc joins after 6c,
 * and eBoard is never offered here (EB2).
 */
export const AREA_TYPE_DEFAULT_MODULES: Readonly<Record<PropertyLocationKind, LocationModule[]>> = {
  [PropertyLocationKind.Stable]: [LocationModule.Compliance, LocationModule.TailBite],
  [PropertyLocationKind.Room]: [LocationModule.Compliance],
  [PropertyLocationKind.Outdoor]: [LocationModule.Compliance],
};

/**
 * "Standard for nye": the defaults a new type of the kind starts with, as Skallen's categories give them (every module
 * the kind may carry): Stald starts in Compliance and Halebid, Rum and Udendørs in Compliance.
 */
export function newTypeDefaults(kind: PropertyLocationKind): LocationModule[] {
  return [...AREA_TYPE_DEFAULT_MODULES[kind]];
}

/**
 * The colour a new stable type starts with: the first palette colour no type (live or closed) has, else the first
 * one, as in Skallen. Other kinds carry no colour.
 */
export function newTypeColor(kind: PropertyLocationKind, types: readonly Pick<AreaTypeModel, 'color'>[]): string | null {
  if (kind !== PropertyLocationKind.Stable) {
    return null;
  }
  const used = new Set(types.map(t => t.color));
  return AREA_TYPE_PALETTE.find(color => !used.has(color)) ?? AREA_TYPE_PALETTE[0];
}

/** "n navne · Bruges på n ejendomme" (AreaTypeUsageModel). */
export interface AreaTypeUsageModel {
  /** The open types. */
  typeCount: number;
  /** The live properties with a live area of an open type. */
  propertyCount: number;
}
