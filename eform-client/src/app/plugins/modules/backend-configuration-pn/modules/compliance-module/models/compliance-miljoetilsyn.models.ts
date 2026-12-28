/** "Egenkontrol › Program › Miljøtilsyn" (E3), as ComplianceMiljoetilsynController.cs answers it. */

export interface MiljoetilsynPropertyRow {
  id: number;
  name: string;
  address: string | null;
  zipCode: string | null;
  city: string | null;
  chr: string | null;
  cvr: string | null;
  ownerName: string | null;
  controlPlanCount: number;
  technologyCount: number;
  tankCount: number;
  stallSectionCount: number;
  /** "Opsat": the property is in the Miljøtilsyn setup. */
  isSetUp: boolean;
}

export interface MiljoetilsynPropertyListModel {
  /** False until Microting has published Miljøtilsyn on the tenant. */
  setPublished: boolean;
  items: MiljoetilsynPropertyRow[];
}

export type MiljoetilsynStatusFilter = 'all' | 'notSetUp' | 'setUp';

export interface MiljoetilsynElement {
  setTemplateId: number;
  name: string;
}

export interface MiljoetilsynElementGroup {
  name: string;
  elements: MiljoetilsynElement[];
}

export interface MiljoetilsynTank {
  id: number;
  name: string;
  isOpen: boolean;
  hasAlarm: boolean;
  /** Nedlagt; null while the tank is open. */
  closedAt: string | null;
  closedReason: string | null;
  /** The tank has had a control: its type is changed only with "Skift type". */
  hasHadControl: boolean;
}

export interface MiljoetilsynOldTank {
  name: string;
  isOpen: boolean | null;
  hasAlarm: boolean | null;
}

export interface MiljoetilsynPropertySetup {
  propertyId: number;
  name: string;
  elementIds: number[];
  tanks: MiljoetilsynTank[];
  oldTanks: MiljoetilsynOldTank[];
}

export interface MiljoetilsynSetupModel {
  groups: MiljoetilsynElementGroup[];
  properties: MiljoetilsynPropertySetup[];
}

export interface MiljoetilsynTankSave {
  id: number;
  name: string;
  isOpen: boolean;
  hasAlarm: boolean;
}

export interface MiljoetilsynPropertySave {
  propertyId: number;
  elementIds: number[];
  tanks: MiljoetilsynTankSave[];
}

export interface MiljoetilsynSetupSaveModel {
  properties: MiljoetilsynPropertySave[];
}

export interface MiljoetilsynTankCreateModel {
  name: string;
  isOpen: boolean;
  hasAlarm: boolean;
}

/** The ids of the chosen properties as the step 1 address carries them (`?propertyIds=1,2`). */
export function parsePropertyIds(value: string | null | undefined): number[] {
  const ids = (value ?? '').split(',').map(x => Number(x.trim())).filter(x => Number.isInteger(x) && x > 0);
  return [...new Set(ids)];
}

/**
 * "Gyllebeholder N" for a new tank: the lowest N from 1 that no tank of the property (open or closed) carries,
 * case ignored, so the shared areas never refuse the name as taken.
 */
export function nextTankName(taken: string[], base: string): string {
  const names = new Set(taken.map(x => x.trim().toLocaleLowerCase('da')));
  let n = 1;
  while (names.has(`${base} ${n}`.toLocaleLowerCase('da'))) {
    n++;
  }
  return `${base} ${n}`;
}
