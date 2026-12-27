#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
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
    public static void Apply(FormField field, ControlFieldFacts facts) => Apply(field, facts, null);

    /// <summary>
    /// As <see cref="Apply(FormField, ControlFieldFacts)"/>; with <paramref name="rules2"/> (C1, the app announced
    /// <see cref="ClientRules.FieldRules2"/>) also the limit operators and the follow-up details. Null is today's wire:
    /// no limit operator and no field 5-8.
    /// </summary>
    public static void Apply(FormField field, ControlFieldFacts facts, ClientRulesWire? rules2)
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
            var conditionValue = WireConditionValue(facts, rule, rules2);
            if (conditionValue == null)
            {
                continue;
            }

            var wire = new FieldRuleWire
            {
                Id = rule.RuleId,
                Condition = (int)rule.Condition,
                ConditionValue = conditionValue,
                Action = (int)rule.Action
            };
            if (rules2 != null)
            {
                AddFollowUpDetails(wire, field, rule, rules2);
            }

            field.Rules.Add(wire);
        }
    }

    /// <summary>
    /// C1: what the app says the rule will do (FieldRuleWire 5-8): a follow-up's title (its own text, or the field's
    /// label), urgency, group name ("" = til fordeling) and days; a reminder's days.
    /// </summary>
    private static void AddFollowUpDetails(FieldRuleWire wire, FormField field, RuleSpec rule, ClientRulesWire rules2)
    {
        if (rule.Action is not (FieldRuleAction.CreateFollowUp or FieldRuleAction.SendReminder)
            || !RuleActionValue.TryParse(rule.ActionValue, out var value))
        {
            return;
        }

        wire.Days = value.Days;
        if (rule.Action != FieldRuleAction.CreateFollowUp)
        {
            return;
        }

        wire.FollowUpTitle = ControlFollowUpText.OwnTitle(value) ?? field.Label;
        wire.Urgent = value.Urgent;
        wire.GroupName = value.WorkerTagId is { } tag ? rules2.GroupNames.GetValueOrDefault(tag, "") : "";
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
    private static string? WireConditionValue(ControlFieldFacts facts, RuleSpec rule, ClientRulesWire? rules2)
    {
        if (ComplianceTemplateValidator.IsLimitOperator(rule.Condition))
        {
            // C1: only to an app that reads them, and only with a limit it can read.
            return rules2 != null && facts.FieldType == FieldTypes.Number
                   && ControlRuleEvaluator.TryParseNumber(rule.ConditionValue, out var limit)
                ? limit.ToString(CultureInfo.InvariantCulture)
                : null;
        }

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

/// <summary>C1: what the wire of an app that announced <see cref="ClientRules.FieldRules2"/> needs besides the facts.</summary>
internal sealed record ClientRulesWire(IReadOnlyDictionary<int, string> GroupNames)
{
    public static readonly ClientRulesWire NoGroups = new(new Dictionary<int, string>());

    /// <summary>The names of the worker groups (SDK tags) <paramref name="tagIds"/>; none read for no id.</summary>
    internal static async Task<ClientRulesWire> ReadAsync(MicrotingDbContext sdk, IReadOnlyCollection<int> tagIds,
        CancellationToken ct) =>
        tagIds.Count == 0
            ? NoGroups
            : new ClientRulesWire(await sdk.Tags.AsNoTracking().Where(t => tagIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => t.Name ?? "", ct).ConfigureAwait(false));
}
