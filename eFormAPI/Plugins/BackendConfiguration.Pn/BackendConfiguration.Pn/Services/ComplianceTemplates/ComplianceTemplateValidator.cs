#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ControlRules;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// What the server accepts in a compliance template. Every check returns localization keys
/// (<see cref="ComplianceTemplateErrors"/>), empty when the input is accepted; nothing here changes its input, except
/// <see cref="ClearFrequencies"/>.
/// </summary>
public static class ComplianceTemplateValidator
{
    public const int MaxNameLength = 250;

    public const int MinDays = 1;
    public const int MaxDays = 365;

    /// <summary>The CheckBox answers a condition can test.</summary>
    public const string CheckBoxChecked = "checked";
    public const string CheckBoxUnchecked = "unchecked";

    /// <summary>
    /// The field types offered: the eight of part 1 and, from part 4, Signature, ShowPdf (a SOP) and info text
    /// ("None"). Every other type (FieldGroup and the rest) is refused.
    /// </summary>
    public static readonly IReadOnlyList<string> OfferedFieldTypes =
    [
        FieldTypes.Text, FieldTypes.Number, FieldTypes.CheckBox, FieldTypes.SingleSelect, FieldTypes.MultiSelect,
        FieldTypes.Date, FieldTypes.Comment, FieldTypes.Picture, FieldTypes.Signature, FieldTypes.ShowPdf,
        FieldTypes.None
    ];

    private static readonly HashSet<string> AnswerFieldTypes =
        [FieldTypes.CheckBox, FieldTypes.SingleSelect, FieldTypes.MultiSelect];

    public static bool HasOptions(string fieldType) =>
        fieldType is FieldTypes.SingleSelect or FieldTypes.MultiSelect;

    /// <summary>ShowPdf and info text: shown to the worker, never answered, so never required.</summary>
    public static bool IsAnswerable(string fieldType) => fieldType is not (FieldTypes.ShowPdf or FieldTypes.None);

    /// <summary>The name (in Danish), every field, and that every field fits the template's type.</summary>
    public static IReadOnlyList<string> Validate(ComplianceTemplateModel model, int danishLanguageId)
    {
        var errors = new List<string>(ValidateName(
            model.Texts.FirstOrDefault(x => x.LanguageId == danishLanguageId)?.Name));
        foreach (var field in model.Fields)
        {
            errors.AddRange(ValidateField(field));
        }

        if (!model.Fields.All(x => FitsType(model.Type, x)))
        {
            errors.Add(ComplianceTemplateErrors.FieldsDoNotFit);
        }

        return errors.Distinct().ToList();
    }

    /// <summary>
    /// Whether a field fits a template of the type. A Logbook accepts every field a scheduled control accepts, but no
    /// SendReminder rule: a reminder re-notifies a planned task, and a logbook entry has none.
    /// </summary>
    public static bool FitsType(ControlTemplateType type, ComplianceFieldModel field) =>
        type != ControlTemplateType.Logbook || field.Rules.All(x => x.Action != FieldRuleAction.SendReminder);

    /// <summary>A Logbook has no frequency ("Vis feltet"): every field is always shown (design bug D2).</summary>
    public static void ClearFrequencies(IEnumerable<ComplianceFieldModel> fields)
    {
        foreach (var field in fields)
        {
            field.FrequencyUnit = null;
            field.FrequencyEvery = null;
        }
    }

    /// <summary>
    /// The worker tags named by the CreateFollowUp rules ("g="), for a model <see cref="Validate"/> accepted. Whether
    /// each is a live worker tag needs the database: the template service checks it.
    /// </summary>
    public static IReadOnlySet<int> FollowUpGroupIds(ComplianceTemplateModel model) =>
        model.Fields.SelectMany(x => x.Rules)
            .Where(x => x.Action == FieldRuleAction.CreateFollowUp)
            .Select(x => RuleActionValue.TryParse(x.ActionValue, out var value) ? value.WorkerTagId : null)
            .OfType<int>()
            .ToHashSet();

    /// <summary>A template name: required, at most <see cref="MaxNameLength"/> characters.</summary>
    public static IReadOnlyList<string> ValidateName(string? name) =>
        IsValidName(name) ? [] : [ComplianceTemplateErrors.TemplateNameInvalid];

    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= MaxNameLength;

    public static IReadOnlyList<string> ValidateField(ComplianceFieldModel field)
    {
        if (!OfferedFieldTypes.Contains(field.FieldType))
        {
            return [ComplianceTemplateErrors.FieldTypeNotOffered];
        }

        var errors = new List<string>();
        if (field.Required && !IsAnswerable(field.FieldType))
        {
            errors.Add(ComplianceTemplateErrors.FieldNotAnswerable);
        }

        if (!ComplianceFrequencyOptions.IsAllowed(field.FrequencyUnit, field.FrequencyEvery))
        {
            errors.Add(ComplianceTemplateErrors.FrequencyNotOffered);
        }

        decimal? min = null, max = null;
        if (field.FieldType == FieldTypes.Number)
        {
            if (!TryParseLimit(field.MinValue, out min) || !TryParseLimit(field.MaxValue, out max))
            {
                errors.Add(ComplianceTemplateErrors.LimitNotANumber);
            }
            else if (min > max)
            {
                errors.Add(ComplianceTemplateErrors.MinAboveMax);
            }

            if (field.DecimalCount is < 0)
            {
                errors.Add(ComplianceTemplateErrors.DecimalCountInvalid);
            }
        }

        var optionKeys = HasOptions(field.FieldType)
            ? field.Options.Select(x => x.Key?.Trim() ?? string.Empty).ToList()
            : [];
        if (optionKeys.Any(string.IsNullOrEmpty) || optionKeys.Distinct().Count() != optionKeys.Count)
        {
            errors.Add(ComplianceTemplateErrors.OptionKeysNotUnique);
        }

        foreach (var rule in field.Rules)
        {
            errors.AddRange(ValidateRule(rule, field.FieldType, optionKeys, min, max));
        }

        return errors.Distinct().ToList();
    }

    private static IEnumerable<string> ValidateRule(ComplianceFieldRuleModel rule, string fieldType,
        IReadOnlyCollection<string> optionKeys, decimal? min, decimal? max)
    {
        if (!Enum.IsDefined(rule.Condition) || !Enum.IsDefined(rule.Action))
        {
            yield return ComplianceTemplateErrors.RuleInvalid;
            yield break;
        }

        switch (rule.Condition)
        {
            case FieldRuleCondition.Equals or FieldRuleCondition.NotEquals:
                if (!AnswerFieldTypes.Contains(fieldType))
                {
                    yield return ComplianceTemplateErrors.RuleConditionNotForFieldType;
                }
                else
                {
                    var answers = fieldType == FieldTypes.CheckBox
                        ? [CheckBoxChecked, CheckBoxUnchecked]
                        : optionKeys;
                    if (string.IsNullOrEmpty(rule.ConditionValue) || !answers.Contains(rule.ConditionValue))
                    {
                        yield return ComplianceTemplateErrors.RuleUnknownOption;
                    }
                }

                break;
            case FieldRuleCondition.LessThan or FieldRuleCondition.LessOrEqual or FieldRuleCondition.GreaterThan
                or FieldRuleCondition.GreaterOrEqual:
                // C1's limit operators: the limit is the rule's own number, so no Min/Max is needed.
                if (fieldType != FieldTypes.Number)
                {
                    yield return ComplianceTemplateErrors.RuleConditionNotForFieldType;
                }
                else if (!TryParseLimit(rule.ConditionValue, out var limit) || limit == null)
                {
                    yield return ComplianceTemplateErrors.RuleLimitNotANumber;
                }

                break;
            default:
                if (fieldType != FieldTypes.Number)
                {
                    yield return ComplianceTemplateErrors.RuleConditionNotForFieldType;
                    break;
                }

                var limitSet = rule.Condition switch
                {
                    FieldRuleCondition.BelowMin => min != null,
                    FieldRuleCondition.AboveMax => max != null,
                    _ => min != null || max != null
                };
                if (!limitSet)
                {
                    yield return ComplianceTemplateErrors.RuleLimitMissing;
                }

                if (!string.IsNullOrEmpty(rule.ConditionValue))
                {
                    yield return ComplianceTemplateErrors.RuleValueNotAllowed;
                }

                break;
        }

        if (rule.Action is FieldRuleAction.CreateFollowUp or FieldRuleAction.SendReminder)
        {
            // Days as today ("7"); a follow-up may add a group and urgency ("7;g=12;u=1"), a reminder may not.
            if (!RuleActionValue.TryParse(rule.ActionValue, out var value))
            {
                yield return ComplianceTemplateErrors.RuleDaysOutOfRange;
            }
            else if (rule.Action == FieldRuleAction.SendReminder
                     && (value.WorkerTagId != null || value.Urgent || value.HasFollowUpExtras))
            {
                yield return ComplianceTemplateErrors.RuleOptionsOnlyForFollowUp;
            }
            else if (value.Text != null && !RuleActionValue.IsValidText(value.Text))
            {
                yield return ComplianceTemplateErrors.RuleTextInvalid;
            }
        }
        else if (!string.IsNullOrEmpty(rule.ActionValue))
        {
            yield return ComplianceTemplateErrors.RuleValueNotAllowed;
        }
    }

    /// <summary>C1's limit operators (rules 4c): the rule's ConditionValue is the limit.</summary>
    internal static bool IsLimitOperator(FieldRuleCondition condition) =>
        condition is FieldRuleCondition.LessThan or FieldRuleCondition.LessOrEqual or FieldRuleCondition.GreaterThan
            or FieldRuleCondition.GreaterOrEqual;

    /// <summary>
    /// A limit as it is stored: trimmed, a decimal comma as a point ("2,5" is "2.5"), null when empty. Only for a
    /// value <see cref="ValidateField"/> accepted.
    /// </summary>
    public static string? NormalizeLimit(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().Replace(',', '.');

    /// <summary>Empty is "no limit" (true, null); otherwise an invariant number, a decimal comma accepted.</summary>
    private static bool TryParseLimit(string? value, out decimal? limit)
    {
        limit = null;
        var normalized = NormalizeLimit(value);
        if (normalized == null)
        {
            return true;
        }

        if (!decimal.TryParse(normalized, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        limit = parsed;
        return true;
    }
}
