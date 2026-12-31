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
  /** The retired general Fodersystem: shown only because a property already has it, never ticked by the row box. */
  retired?: boolean;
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

// ------------------------------------------------------------------ step 2, Staldafsnit (E4)

export interface MiljoetilsynStable {
  id: number;
  name: string;
}

export interface MiljoetilsynSection {
  id: number;
  name: string;
  /** The stable the section is in; null at the top. */
  stableName: string | null;
  /** The per-section task (Gylleudslusning) is on here. */
  isOn: boolean;
  /** A control was made here: × closes the section and keeps its history. */
  hasHadControl: boolean;
}

export interface MiljoetilsynPropertySections {
  propertyId: number;
  name: string;
  stables: MiljoetilsynStable[];
  sections: MiljoetilsynSection[];
}

export interface MiljoetilsynSectionsModel {
  /** The set's per-section tasks; empty while it has none. */
  sectionElements: MiljoetilsynElement[];
  /** The chosen properties with a per-section task ticked in step 1. */
  properties: MiljoetilsynPropertySections[];
  /** The names of the others. */
  without: string[];
}

export interface MiljoetilsynSectionsCreateModel {
  count: number;
  name: string;
  /** Skallen's Navn / Fra / Til: the exact names to make; names the property already has are skipped. */
  names?: string[];
  stableId: number | null;
  isOn: boolean;
}

export interface MiljoetilsynSectionsSaveModel {
  properties: {propertyId: number; sectionIds: number[]}[];
}

// ------------------------------------------------------------------ step 3, Tjeklister (E4)

export interface MiljoetilsynTemplateOption {
  id: number;
  name: string;
  /** The checklist's folder path ("Miljøtilsyn › Kontrolplan"); null without a folder. */
  folder?: string | null;
  /** The Danish labels of the checklist's points. */
  points?: string[];
}

export interface MiljoetilsynTaskTemplate {
  setTemplateId: number;
  name: string;
  /** The area the element sits in in step 1 (Kontrolplan, Miljøteknologi, ...). */
  group?: string;
  /** The task sits in Miljøteknologi ("Drift af ..."). */
  isTechnology?: boolean;
  /** The set row's own checklist ("Standard"). */
  ownTemplateId: number;
  perSection: boolean;
  /** The checklist for all; null is the own. */
  controlTemplateId: number | null;
  noTemplate: boolean;
}

/** A task's checklist: null and noTemplate false is "as for all" on a property, the own one for all. */
export interface MiljoetilsynTemplateChoice {
  setTemplateId: number;
  controlTemplateId: number | null;
  noTemplate: boolean;
}

export interface MiljoetilsynTankTemplate {
  id: number;
  name: string;
  isOpen: boolean;
  hasAlarm: boolean;
  /** The checklist the tank's type fixes; null when Miljøtilsyn has none for it. */
  templateName: string | null;
}

export interface MiljoetilsynPropertyTemplates {
  propertyId: number;
  name: string;
  choices: MiljoetilsynTemplateChoice[];
  sectionCount: number;
  tanks: MiljoetilsynTankTemplate[];
}

export interface MiljoetilsynTemplatesModel {
  options: MiljoetilsynTemplateOption[];
  tasks: MiljoetilsynTaskTemplate[];
  properties: MiljoetilsynPropertyTemplates[];
}

export interface MiljoetilsynTemplatesSaveModel {
  propertyIds: number[];
  forAll: MiljoetilsynTemplateChoice[];
  properties: {propertyId: number; choices: MiljoetilsynTemplateChoice[]}[];
}

/** A checklist select's value: a template id, "none" (Ingen skabelon) or "standard" (as for all, on a property). */
export type MiljoetilsynChoiceValue = number | 'none' | 'standard';

export function choiceValue(choice: {controlTemplateId: number | null; noTemplate: boolean} | undefined,
                            standard: MiljoetilsynChoiceValue): MiljoetilsynChoiceValue {
  if (!choice) {
    return standard;
  }
  return choice.noTemplate ? 'none' : choice.controlTemplateId ?? standard;
}

export function choiceOf(setTemplateId: number, value: MiljoetilsynChoiceValue): MiljoetilsynTemplateChoice {
  return {
    setTemplateId,
    controlTemplateId: typeof value === 'number' ? value : null,
    noTemplate: value === 'none',
  };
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

/**
 * Skallen's names for "Opret mange": Fra and Til both empty is just the name; otherwise "Navn Fra" … "Navn Til"
 * (Til below Fra becomes Fra, at most 100 names).
 */
export function sectionNames(name: string, from: number | null, to: number | null): string[] {
  const prefix = name.trim();
  if (!prefix) {
    return [];
  }
  const hasFrom = from !== null && Number.isFinite(from);
  const hasTo = to !== null && Number.isFinite(to);
  if (!hasFrom && !hasTo) {
    return [prefix];
  }
  const first = hasFrom ? Math.max(1, Math.trunc(from as number)) : 1;
  const last = Math.max(first, Math.min(first + 99, hasTo ? Math.trunc(to as number) : first));
  const names: string[] = [];
  for (let n = first; n <= last; n++) {
    names.push(`${prefix} ${n}`);
  }
  return names;
}
