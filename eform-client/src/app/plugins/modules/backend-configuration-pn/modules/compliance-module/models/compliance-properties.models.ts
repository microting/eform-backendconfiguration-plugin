/** "Compliance (ny)" › "Ejendomme" (R7): CompliancePropertyModels.cs. */

export interface PropertyOverviewModel {
  /** Every live property, whatever the filters ("Viser x af y"). */
  total: number;
  zipCodes: PropertyZipCodeModel[];
  items: PropertyOverviewRow[];
}

export interface PropertyZipCodeModel {
  zip: string;
  city: string | null;
  count: number;
}

export interface PropertyOverviewRow {
  id: number;
  name: string;
  address: string | null;
  street: string | null;
  zipCode: string | null;
  city: string | null;
  chr: string | null;
  cvr: string | null;
  ownerName: string | null;
  openTypedAreaCount: number;
  /** The type colour of the first five areas; null for a type without one. */
  typeColours: (string | null)[];
  /** "Klar til drift" (N5): the items done and shown, from the card's rule. The tag is shown only with readyTotal. */
  readyCount?: number;
  readyTotal?: number;
}

export interface PropertyOverviewRequest {
  search?: string | null;
  zip?: string | null;
}

export interface PropertySaveModel {
  street: string;
  zipCode: string;
  city: string;
  /** Empty: the address line becomes the name (EJD-name C). */
  name: string;
  chr: string | null;
  cvr: string | null;
  ownerName: string | null;
  /** Read on create only. */
  languageIds: number[];
}

export interface PropertySaveResultModel {
  id: number;
}

/** "Slet ejendom" (EM-2): what uses the property, in the dialog's order; empty means it can be deleted. */
export interface PropertyUsageModel {
  items: PropertyUsageItem[];
}

export type PropertyUsageKey =
  'workers' | 'controls' | 'rollouts' | 'areas' | 'adhocTasks' | 'tasks' | 'files' | 'tailBite';

export interface PropertyUsageItem {
  key: PropertyUsageKey;
  count: number;
}

export interface CvrLookupResultModel {
  ownerName: string | null;
}

/** A CVR the lookup is asked about: eight digits. */
export function isLookupCvr(cvr: string | null | undefined): boolean {
  return /^[0-9]{8}$/.test((cvr ?? '').trim());
}

/** "Postnr. og by": the structured postcode and town, or null for an old row without them. */
export function zipCityText(row: Pick<PropertyOverviewRow, 'zipCode' | 'city'>): string | null {
  const text = [row.zipCode, row.city].filter(x => !!x?.trim()).join(' ');
  return text || null;
}

/** The free Address under the name, only when it says something the name does not. */
export function addressUnderName(row: Pick<PropertyOverviewRow, 'name' | 'address'>): string | null {
  const address = row.address?.trim();
  return address && address !== row.name.trim() ? address : null;
}
