/** "Klar til drift" (N5): Infrastructure/Models/CompliancePropertyCard/PropertyReadinessModels.cs, camelCase. */

export type PropertyReadinessKey = 'masterData' | 'areas' | 'workers' | 'miljoeteam' | 'controls';

export interface PropertyReadinessItem {
  key: PropertyReadinessKey;
  ok: boolean;
}

export interface PropertyReadinessModel {
  readyCount: number;
  readyTotal: number;
  /** In the card's order; the eBoard item stays hidden until the eBoard phase. */
  items: PropertyReadinessItem[];
  /** Set while Miljøteam is ok: "Vælg fra Miljøteam" opens "Tildel Miljøteam" on the property. */
  miljoeteamTagId: number | null;
}

/** Each item's text and the text of its button (shown while the item is missing). */
export const READINESS_ITEM_KEYS: Readonly<Record<PropertyReadinessKey, {label: string; action: string}>> = {
  masterData: {label: 'Compliance readiness: Master data (address, CHR, CVR)', action: 'Compliance readiness: Edit master data'},
  areas: {label: 'Compliance readiness: Stables and areas', action: 'Compliance readiness: Set up in Ejendomme setup'},
  workers: {label: 'Compliance readiness: Workers with access', action: 'Compliance readiness: Give access'},
  miljoeteam: {label: 'Compliance readiness: At least one from Miljøteam', action: 'Compliance readiness: Choose from Miljøteam'},
  controls: {label: 'Compliance readiness: Controls set up (Compliance)', action: 'Compliance readiness: Set up in Compliance'},
};
