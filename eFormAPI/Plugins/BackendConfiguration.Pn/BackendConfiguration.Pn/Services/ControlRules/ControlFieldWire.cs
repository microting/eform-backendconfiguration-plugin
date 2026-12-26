#nullable enable
using System;
using System.Globalization;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>
/// What a field of a control-template form adds on the wire (<c>FormField</c> 10-16, capability "field_rules").
/// Fields 1-7 stay as today, except <c>required</c> of a Signature field: an older app cannot draw a signature, so
/// it is never required there, and the template's real "Påkrævet" goes in <c>rules_required</c>.
/// </summary>
internal static class ControlFieldWire
{
    /// <summary>A CheckBox rule's condition value on the wire: checked.</summary>
    private const string CheckBoxCheckedWire = "1";

    /// <summary>A CheckBox rule's condition value on the wire: unchecked.</summary>
    private const string CheckBoxUncheckedWire = "0";

    /// <summary>
    /// Fills fields 10-16 of one field of a control form (switch on). Unit, limits and decimals only for a Number,
    /// and only when set; every rule whose condition the app can read, in the template's order. Applying it twice
    /// gives the same field.
    /// </summary>
    public static void Apply(FormField field, ControlFieldFacts facts)
    {
        field.Control = true;
        field.RulesRequired = facts.Mandatory;
        Relax(field);

        field.ClearUnit();
        field.ClearMinValue();
        field.ClearMaxValue();
        field.ClearDecimals();
        if (facts.FieldType == FieldTypes.Number)
        {
            if (!string.IsNullOrEmpty(facts.Unit)) field.Unit = facts.Unit;
            if (!string.IsNullOrEmpty(facts.MinValue)) field.MinValue = facts.MinValue;
            if (!string.IsNullOrEmpty(facts.MaxValue)) field.MaxValue = facts.MaxValue;
            if (facts.Decimals is { } decimals) field.Decimals = decimals;
        }

        field.Rules.Clear();
        foreach (var rule in facts.Rules)
        {
            var conditionValue = WireConditionValue(facts, rule);
            if (conditionValue == null)
            {
                continue;
            }

            field.Rules.Add(new FieldRuleWire
            {
                Id = rule.RuleId,
                Condition = (int)rule.Condition,
                ConditionValue = conditionValue,
                Action = (int)rule.Action
            });
        }
    }

    /// <summary>
    /// Switch off (I1): only <c>required = false</c> on a Signature field of a control form, so no app ever stalls
    /// on it; the server enforces it through the rules. Nothing else is touched.
    /// </summary>
    public static void Relax(FormField field)
    {
        if (field.FieldType == FieldTypes.Signature)
        {
            field.Required = false;
        }
    }

    /// <summary>
    /// The condition value as the app reads an answer: a select's 0-based option index, a CheckBox's "1"/"0", ""
    /// for a Number's limit conditions. Null (not sent) for a key that is no longer an option, or a condition the
    /// field's type cannot have.
    /// </summary>
    private static string? WireConditionValue(ControlFieldFacts facts, RuleSpec rule)
    {
        if (rule.Condition is not (FieldRuleCondition.Equals or FieldRuleCondition.NotEquals))
        {
            return facts.FieldType == FieldTypes.Number ? string.Empty : null;
        }

        switch (facts.FieldType)
        {
            case FieldTypes.SingleSelect or FieldTypes.MultiSelect:
                return rule.ConditionValue is { } key && IndexOf(facts, key) is var index and >= 0
                    ? index.ToString(CultureInfo.InvariantCulture)
                    : null;
            case FieldTypes.CheckBox:
                return rule.ConditionValue switch
                {
                    ComplianceTemplateValidator.CheckBoxChecked => CheckBoxCheckedWire,
                    ComplianceTemplateValidator.CheckBoxUnchecked => CheckBoxUncheckedWire,
                    _ => null
                };
            default:
                return null;
        }
    }

    private static int IndexOf(ControlFieldFacts facts, string key)
    {
        for (var i = 0; i < facts.OptionKeysInDisplayOrder.Count; i++)
        {
            if (string.Equals(facts.OptionKeysInDisplayOrder[i], key, StringComparison.Ordinal)) return i;
        }

        return -1;
    }
}
