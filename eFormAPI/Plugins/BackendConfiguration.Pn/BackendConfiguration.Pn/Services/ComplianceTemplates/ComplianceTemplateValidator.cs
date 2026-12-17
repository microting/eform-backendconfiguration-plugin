#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// What the server accepts in a compliance template. Every check returns localization keys
/// (<see cref="ComplianceTemplateErrors"/>), empty when the input is accepted; nothing here changes its input.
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
    /// The field types offered: exactly the eight the app renders. Signature, ShowPdf, info text ("None") and the
    /// rest are refused until part 4.
    /// </summary>
    public static readonly IReadOnlyList<string> OfferedFieldTypes =
    [
        FieldTypes.Text, FieldTypes.Number, FieldTypes.CheckBox, FieldTypes.SingleSelect, FieldTypes.MultiSelect,
        FieldTypes.Date, FieldTypes.Comment, FieldTypes.Picture
    ];

    private static readonly HashSet<string> AnswerFieldTypes =
        [FieldTypes.CheckBox, FieldTypes.SingleSelect, FieldTypes.MultiSelect];

    public static bool HasOptions(string fieldType) =>
        fieldType is FieldTypes.SingleSelect or FieldTypes.MultiSelect;

    /// <summary>The name (in Danish) and every field.</summary>
    public static IReadOnlyList<string> Validate(ComplianceTemplateModel model, int danishLanguageId)
    {
        var errors = new List<string>(ValidateName(
            model.Texts.FirstOrDefault(x => x.LanguageId == danishLanguageId)?.Name));
        foreach (var field in model.Fields)
        {
            errors.AddRange(ValidateField(field));
        }

        return errors.Distinct().ToList();
    }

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
            if (!int.TryParse(rule.ActionValue, NumberStyles.None, CultureInfo.InvariantCulture, out var days)
                || days is < MinDays or > MaxDays)
            {
                yield return ComplianceTemplateErrors.RuleDaysOutOfRange;
            }
        }
        else if (!string.IsNullOrEmpty(rule.ActionValue))
        {
            yield return ComplianceTemplateErrors.RuleValueNotAllowed;
        }
    }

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
