import {ComplianceTemplateModel} from './compliance-templates.models';

/**
 * TypeScript mirrors of the control set API (Infrastructure/Models/ComplianceControlSets/ControlSetModels.cs),
 * camelCase as the host serialises them. Enums travel as their numbers.
 */

/** Microting.EformBackendConfigurationBase ControlAppliesTo ("Gælder for"). */
export enum ControlAppliesTo {
  Property = 0,
  EachStable = 1,
  EachRoom = 2,
  EachOutdoor = 3,
}

/** The values of the plugin's RepeatType enum that a rhythm uses. */
export enum ControlRepeatType {
  Day = 1,
  Week = 2,
  Month = 3,
  Year = 4,
}

/** What the editor reads on open (GET templates/{id}/draft, ComplianceTemplateDraftStateModel.cs). */
export interface ComplianceTemplateDraftStateModel {
  /** A control that is not closed uses the template: "Gem" writes the draft. */
  inUse: boolean;
  /** Null when the template has no draft. */
  draft: ComplianceTemplateModel | null;
}

/** One set in "Program"'s list. */
export interface ControlSetListItemModel {
  id: number;
  name: string;
  isLocked: boolean;
  /** The live templates of the set. */
  templateCount: number;
  /** "Sættet er opdateret, kør udrulningen igen". */
  updatedSinceLastRun: boolean;
  /** Microting's locked "Miljøtilsyn", or the customer's own control. */
  kind: ControlSetKind;
  /** The set's newest live rollout ("its run"); null before the first Start. */
  rolloutId: number | null;
  /** "Kørt N gange": the highest run number; 0 when it has not run. */
  runCount: number;
  /** "Senest gemt": when the latest run started (UTC, ISO); null when it has not run. */
  lastRunAt: string | null;
  /** "· M ejendomme": the live properties of the rollout. */
  propertyCount: number;
  /** "Opretter": the Danish names of the first four templates, in order. */
  taskNames: string[];
}

/** ControlSetKinds.cs. */
export type ControlSetKind = 'miljoetilsyn' | 'own';

/** Microting's locked "Miljøtilsyn" (ControlSetKinds.Miljoetilsyn). */
export const isMiljoetilsyn = (set: {kind: ControlSetKind}): boolean => set.kind === 'miljoetilsyn';

/** A set with its templates in order. */
export interface ControlSetModel {
  id: number;
  name: string;
  description: string | null;
  isLocked: boolean;
  templates: ControlSetTemplateModel[];
}

/**
 * The name and description of a new or renamed set. "Ny kontrol" and "Redigér kontrol" send the templates too, saved
 * with the name in one transaction (at least one); left out, the set's templates stay as they are.
 */
export interface ControlSetCreateModel {
  name: string | null;
  description: string | null;
  templates?: ControlSetTemplateModel[];
}

/**
 * One template of a set. On save only controlTemplateId, appliesTo and the fallback are read; the order is the order
 * of the list. The rest is given by the server.
 */
export interface ControlSetTemplateModel {
  controlTemplateId: number;
  /** The template's Danish name. */
  templateName: string;
  sortOrder: number;
  appliesTo: ControlAppliesTo;
  /**
   * The rhythm of a template whose fields are all "Altid". The server stores one (default "Hver måned") only for
   * such a template, so a value here is what tells the editor to ask for it.
   */
  fallbackRepeatType: ControlRepeatType | null;
  fallbackRepeatEvery: number | null;
  /** The control's rhythm in Danish, e.g. "Hver måned (Vandmåler aflæst)", or "Ingen felter vises". */
  rhythmText: string;
  fieldCount: number;
}
