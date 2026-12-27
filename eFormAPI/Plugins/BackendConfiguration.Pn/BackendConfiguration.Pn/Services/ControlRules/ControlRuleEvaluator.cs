#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>Which rules fire for a set of canonical answers. Pure: no database, no clock.</summary>
internal static class ControlRuleEvaluator
{
    /// <param name="canonicalAnswers">Field id to the stored canonical value (option key(s) "|"-joined,
    /// "checked"/"unchecked", number text); absent = no value row.</param>
    public static IReadOnlyList<FiredRule> Evaluate(IReadOnlyList<RuleField> fields,
        IReadOnlyDictionary<int, string?> canonicalAnswers, RuleEvidence evidence)
    {
        var fired = new List<FiredRule>();
        foreach (var field in fields)
        {
            canonicalAnswers.TryGetValue(field.FieldId, out var answer);
            foreach (var rule in field.Rules)
            {
                if (!Matches(field, rule, answer))
                {
                    continue;
                }

                var missing = rule.Action switch
                {
                    FieldRuleAction.RequirePhoto => !evidence.HasPhoto,
                    FieldRuleAction.RequireComment => !evidence.HasComment,
                    _ => false
                };
                fired.Add(new FiredRule(field.FieldId, rule.RuleId, rule.Action, missing, rule.ActionValue));
            }
        }

        return fired;
    }

    /// <summary>Comma or point, invariant, optional leading sign; nothing else.</summary>
    public static bool TryParseNumber(string? text, out decimal value)
    {
        value = 0;
        var normalized = ComplianceTemplateValidator.NormalizeLimit(text);
        return normalized is not null
               && decimal.TryParse(normalized,
                   NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                   out value);
    }

    private static bool Matches(RuleField field, RuleSpec rule, string? answer)
    {
        switch (field.FieldType)
        {
            case FieldTypes.SingleSelect:
                if (string.IsNullOrEmpty(answer)) return false;
                return Compare(rule, answer == rule.ConditionValue);
            case FieldTypes.MultiSelect:
                if (string.IsNullOrEmpty(answer)) return false;
                return Compare(rule, Array.IndexOf(answer.Split('|'), rule.ConditionValue) >= 0);
            case FieldTypes.CheckBox:
                var state = answer == ComplianceTemplateValidator.CheckBoxChecked
                    ? ComplianceTemplateValidator.CheckBoxChecked
                    : ComplianceTemplateValidator.CheckBoxUnchecked;
                return Compare(rule, state == rule.ConditionValue);
            case FieldTypes.Number:
                if (!TryParseNumber(answer, out var number)) return false;
                var below = field.Min is { } min && number < min;
                var above = field.Max is { } max && number > max;
                return rule.Condition switch
                {
                    FieldRuleCondition.BelowMin => below,
                    FieldRuleCondition.AboveMax => above,
                    FieldRuleCondition.OutsideLimits => below || above,
                    // C1: the limit is the rule's own number; a limit that is no number fires nothing.
                    FieldRuleCondition.LessThan => TryParseNumber(rule.ConditionValue, out var lt) && number < lt,
                    FieldRuleCondition.LessOrEqual => TryParseNumber(rule.ConditionValue, out var le) && number <= le,
                    FieldRuleCondition.GreaterThan => TryParseNumber(rule.ConditionValue, out var gt) && number > gt,
                    FieldRuleCondition.GreaterOrEqual =>
                        TryParseNumber(rule.ConditionValue, out var ge) && number >= ge,
                    _ => false
                };
            default:
                return false;
        }
    }

    private static bool Compare(RuleSpec rule, bool equal) => rule.Condition switch
    {
        FieldRuleCondition.Equals => equal,
        FieldRuleCondition.NotEquals => !equal,
        _ => false
    };
}
