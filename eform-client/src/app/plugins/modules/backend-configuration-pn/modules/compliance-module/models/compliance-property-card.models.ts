/**
 * TypeScript mirrors of the property card API (Infrastructure/Models/CompliancePropertyCard/PropertyCardModels.cs),
 * camelCase as the host serialises them. Enums travel as their numbers.
 */
import {PropertyLocationKind} from './compliance-locations.models';

/** The card's header and "Stamdata". The structured fields are null on properties made before them. */
export interface PropertyCardModel {
  id: number;
  name: string;
  address: string | null;
  street: string | null;
  zipCode: string | null;
  city: string | null;
  chr: string | null;
  cvr: string | null;
  ownerName: string | null;
}

/** Why "Genåbn" is not offered: the area above is closed, or a type of the areas it would reopen is closed. */
export type PropertyCardReopenBlock = 'parent' | 'type';

/** What a closed area's row says instead of "Genåbn". */
export const REOPEN_BLOCK_KEYS: Readonly<Record<PropertyCardReopenBlock, string>> = {
  parent: 'Compliance property card: Reopen the area above first',
  type: 'Compliance property card: The type is closed',
};

/** One row of "Afsluttede (n)", parents before their children. */
export interface PropertyCardClosedAreaModel {
  id: number;
  parentId: number | null;
  name: string;
  kind: PropertyLocationKind;
  areaTypeId: number | null;
  closedAt: string;
  /** Null when "Genåbn" goes through. */
  reopenBlockedBy: PropertyCardReopenBlock | null;
}

export interface PropertyCardRolloutModel {
  rolloutId: number;
  name: string;
  controlSetName: string;
  liveControlCount: number;
}

/** "Kontroller": the rollouts on the property (the card shows only the total), and every live control on it. */
export interface PropertyCardControlsModel {
  rollouts: PropertyCardRolloutModel[];
  liveControlCount: number;
}

/** The address as one line: the structured one when it is set, else the free one. */
export function propertyAddressLine(card: Pick<PropertyCardModel, 'address' | 'street' | 'zipCode' | 'city'>): string {
  if (card.street) {
    const town = [card.zipCode, card.city].filter(Boolean).join(' ');
    return town ? `${card.street}, ${town}` : card.street;
  }
  return card.address ?? '';
}
