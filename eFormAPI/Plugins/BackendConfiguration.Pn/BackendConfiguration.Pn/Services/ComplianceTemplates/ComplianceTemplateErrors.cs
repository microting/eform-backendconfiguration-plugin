#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>The localization keys (Resources/localization.json) of the compliance template refusals.</summary>
public static class ComplianceTemplateErrors
{
    public const string TemplateNameInvalid = "ComplianceTemplateNameInvalid";
    public const string FolderNameInvalid = "ComplianceFolderNameInvalid";
    public const string FieldTypeNotOffered = "ComplianceFieldTypeNotOffered";
    public const string FrequencyNotOffered = "ComplianceFrequencyNotOffered";
    public const string LimitNotANumber = "ComplianceLimitNotANumber";
    public const string MinAboveMax = "ComplianceMinAboveMax";
    public const string DecimalCountInvalid = "ComplianceDecimalCountInvalid";
    public const string OptionKeysNotUnique = "ComplianceOptionKeysNotUnique";
    public const string RuleInvalid = "ComplianceRuleInvalid";
    public const string RuleConditionNotForFieldType = "ComplianceRuleConditionNotForFieldType";
    public const string RuleUnknownOption = "ComplianceRuleUnknownOption";
    public const string RuleLimitMissing = "ComplianceRuleLimitMissing";
    public const string RuleDaysOutOfRange = "ComplianceRuleDaysOutOfRange";
    public const string RuleValueNotAllowed = "ComplianceRuleValueNotAllowed";
    public const string RuleOptionsOnlyForFollowUp = "ComplianceRuleOptionsOnlyForFollowUp";
    public const string RuleLimitNotANumber = "ComplianceRuleLimitNotANumber";
    public const string RuleTextInvalid = "ComplianceRuleTextInvalid";
    public const string RuleGroupUnknown = "ComplianceRuleGroupUnknown";
    public const string FieldNotAnswerable = "ComplianceFieldNotAnswerable";
    public const string SopNotPdf = "ComplianceSopNotPdf";
    public const string SopNotFound = "ComplianceSopNotFound";
    public const string SopStorageUnavailable = "ComplianceSopStorageUnavailable";
    public const string TemplateTypeNotCreatable = "ComplianceTemplateTypeNotCreatable";
    public const string TemplateTypeLocked = "ComplianceTemplateTypeLocked";
    public const string FieldsDoNotFit = "ComplianceTemplateFieldsDoNotFit";
    public const string TemplateLocked = "ComplianceTemplateLocked";
    public const string FolderLocked = "ComplianceFolderLocked";
    public const string TranslationUnavailable = "ComplianceTranslationUnavailable";
    public const string FolderNotEmpty = "ComplianceFolderNotEmpty";
    public const string FolderParentInvalid = "ComplianceFolderParentInvalid";
    public const string FolderTooDeep = "ComplianceFolderTooDeep";
    public const string TemplatesToMoveRequired = "ComplianceTemplatesToMoveRequired";
    public const string TemplateNotFound = "ComplianceTemplateNotFound";
    public const string FolderNotFound = "ComplianceFolderNotFound";
    public const string FieldNotFound = "ComplianceFieldNotFound";
    public const string FieldTypeChanged = "ComplianceFieldTypeChanged";
    public const string LanguageNotFound = "ComplianceLanguageNotFound";
    public const string RequestBodyRequired = "ComplianceRequestBodyRequired";
    public const string UnexpectedError = "ComplianceTemplatesUnexpectedError";
}
