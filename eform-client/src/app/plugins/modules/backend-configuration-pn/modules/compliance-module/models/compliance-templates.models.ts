/**
 * TypeScript mirrors of the compliance template API (Infrastructure/Models/ComplianceTemplates/*.cs), camelCase as
 * the host serialises them. Enums travel as their numbers.
 */

/** Microting.EformBackendConfigurationBase ControlTemplateType. Only ScheduledControl can be created in part 2. */
export enum ControlTemplateType {
  ScheduledControl = 1,
  Logbook = 2,
  BoardTask = 3,
}

/** Microting.eForm FieldFrequencyUnit ("Vis feltet"). */
export enum FieldFrequencyUnit {
  Week = 1,
  Month = 2,
  Never = 3,
  /** "Hver N. dag" (SDK 11.0.4). */
  Day = 4,
}

/** Microting.EformBackendConfigurationBase FieldRuleCondition. */
export enum FieldRuleCondition {
  Equals = 1,
  NotEquals = 2,
  BelowMin = 3,
  AboveMax = 4,
  OutsideLimits = 5,
  /** Number: the answer is below the rule's own limit (ConditionValue, an invariant number). */
  LessThan = 6,
  LessOrEqual = 7,
  GreaterThan = 8,
  GreaterOrEqual = 9,
}

/** Microting.EformBackendConfigurationBase FieldRuleAction. */
export enum FieldRuleAction {
  RequirePhoto = 1,
  RequireComment = 2,
  CreateFollowUp = 3,
  SendReminder = 4,
}

/** The CheckBox answers a condition can test (ComplianceTemplateValidator.CheckBoxChecked/Unchecked). */
export const CHECKBOX_CHECKED = 'checked';
export const CHECKBOX_UNCHECKED = 'unchecked';

// ---------------------------------------------------------------- folders

export interface ComplianceFolderModel {
  id: number;
  name: string;
  parentId: number | null;
  sortOrder: number;
  isLocked: boolean;
  /** Live templates in this folder and in every folder below it. */
  templateCount: number;
  children: ComplianceFolderModel[];
}

export interface ComplianceFolderCreateModel {
  name: string;
  parentId: number | null;
}

export interface ComplianceFolderUpdateModel {
  name: string;
  parentId: number | null;
  sortOrder: number;
}

// ---------------------------------------------------------------- list

/** The list's filters; each one left empty does not filter. */
export interface ComplianceTemplateListRequest {
  folderId?: number | null;
  /** "Uden mappe": only templates without a live folder; ignored when folderId is given. */
  withoutFolder?: boolean | null;
  type?: ControlTemplateType | null;
  search?: string | null;
}

export interface ComplianceTemplateListItemModel {
  id: number;
  type: ControlTemplateType;
  /** The Danish name. */
  name: string;
  /** The Danish labels of the first two fields, in form order. */
  firstFieldLabels: string[];
  folderId: number | null;
  folderName: string | null;
  fieldCount: number;
  isLocked: boolean;
  /** "Bruges på N ejendomme": live properties with a control of the template that is not closed. Absent is 0. */
  propertyCount?: number;
  /** "· M med egne punkter": of those, the properties with own points for the template. Absent is 0. */
  ownPointsPropertyCount?: number;
}

/** "Flyt til mappe": the templates go into the folder, or out of every folder when it is null. */
export interface ComplianceTemplateMoveModel {
  templateIds: number[];
  folderId: number | null;
}

/** "Oversæt N skabeloner" (GET templates/translation-status). */
export interface ComplianceTemplateTranslationStatusModel {
  /** Templates with a text that misses a translation in an active language. */
  templateCount: number;
  /** False on a host without a translation service: no button. */
  available: boolean;
}

/** The outcome of "Oversæt N skabeloner" (POST templates/translate). */
export interface ComplianceTemplateTranslationResultModel {
  templates: number;
  translated: number;
  /** Texts the translator did not answer; the next run tries them again. */
  untranslated: number;
  stopped: boolean;
  /** Templates that still miss a translation: the button's new N. */
  remaining: number;
}

/** One property a template is used on (GET templates/{id}/usage). */
export interface ComplianceTemplateUsageModel {
  propertyId: number;
  propertyName: string;
  hasOwnPoints: boolean;
}

export interface ComplianceTemplateCreateModel {
  name: string;
  type: ControlTemplateType;
  folderId: number | null;
}

export interface ComplianceTemplateCopyModel {
  folderId: number | null;
  /** "Kopiér som …": the copy's type; left out, the copy keeps the source's type. */
  targetType?: ControlTemplateType;
}

// ---------------------------------------------------------------- editor

/** A field without fieldId is new; a stored field missing from fields is removed on save. */
export interface ComplianceTemplateModel {
  id: number;
  type: ControlTemplateType;
  folderId: number | null;
  isLocked: boolean;
  sourceVersion: number | null;
  /** Read only, sent only while logbooks are on: the template is in use, so its type cannot change. */
  typeLocked?: boolean;
  texts: ComplianceTextModel[];
  fields: ComplianceFieldModel[];
}

export interface ComplianceTextModel {
  languageId: number;
  name: string | null;
  description: string | null;
}

export interface ComplianceFieldModel {
  fieldId: number | null;
  /** Given by the server. */
  fieldKey: string | null;
  /** One of the eleven SDK field type names the editor offers (COMPLIANCE_FIELD_TYPES). */
  fieldType: string;
  required: boolean;
  displayIndex: number;
  texts: ComplianceFieldTextModel[];
  options: ComplianceOptionModel[];
  /** Number only. */
  unitName: string | null;
  /** Number only: an invariant number ("2.5"). */
  minValue: string | null;
  /** Number only: an invariant number ("2.5"). */
  maxValue: string | null;
  /** Number only. */
  decimalCount: number | null;
  /** "Vis feltet": null is always. */
  frequencyUnit: FieldFrequencyUnit | null;
  frequencyEvery: number | null;
  /** Dropped by a later version of a locked template ("udgået"); read only. */
  retired: boolean;
  rules: ComplianceFieldRuleModel[];
  /** ShowPdf only: the PDF attached through the SOP routes; absent or null when there is none. Read only: a save ignores it. */
  sop?: ComplianceSopModel | null;
}

/** The PDF (SOP) of a ShowPdf field: the name it was uploaded with and when (ComplianceSopModels.cs). */
export interface ComplianceSopModel {
  fileName: string;
  uploadedAt: string | null;
}

export interface ComplianceFieldTextModel {
  languageId: number;
  label: string | null;
  description: string | null;
}

export interface ComplianceOptionModel {
  fieldOptionId: number | null;
  /** Unique within the field; given by the server when empty. */
  key: string | null;
  texts: ComplianceOptionTextModel[];
}

export interface ComplianceOptionTextModel {
  languageId: number;
  text: string | null;
}

/** "If the answer ... then ...". Stored only in part 2. */
export interface ComplianceFieldRuleModel {
  condition: FieldRuleCondition;
  /**
   * An option key (checked/unchecked for a CheckBox) for Equals and NotEquals; the limit (a number, "," or ".") for
   * LessThan to GreaterOrEqual; else empty.
   */
  conditionValue: string | null;
  action: FieldRuleAction;
  /** Days (1 to 365) and options for CreateFollowUp and SendReminder (rule-action-value.ts); else empty. */
  actionValue: string | null;
}

// ---------------------------------------------------------------- preview

/** One field of the saved form as the app draws it, plus the unit, limits and decimals of the template's field. */
export interface CompliancePreviewFieldModel {
  id: number;
  label: string;
  description: string;
  fieldType: string;
  required: boolean;
  options: string[];
  unitName: string | null;
  minValue: string | null;
  maxValue: string | null;
  decimalCount: number | null;
  /** ShowPdf only: whether a PDF (SOP) is attached; absent for every other type. */
  hasSop?: boolean;
  /** The label with the unit in brackets when the field has a unit. */
  displayLabel: string;
}
