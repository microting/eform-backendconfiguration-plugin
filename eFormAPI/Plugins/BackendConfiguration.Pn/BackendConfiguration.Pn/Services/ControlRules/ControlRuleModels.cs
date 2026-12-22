#nullable enable
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ControlRules;

public sealed record RuleSpec(int RuleId, FieldRuleCondition Condition, string? ConditionValue, FieldRuleAction Action, string? ActionValue);

internal sealed record RuleField(int FieldId, string FieldType, decimal? Min, decimal? Max, IReadOnlyList<RuleSpec> Rules);

internal sealed record RuleEvidence(bool HasPhoto, bool HasComment);

internal sealed record FiredRule(int FieldId, int RuleId, FieldRuleAction Action, bool EvidenceMissing, string? ActionValue);

/// <summary>A control field as the wire mapping needs it. Public: the public IControlFormFields returns it.</summary>
public sealed record ControlFieldFacts(int FieldId, string FieldType, bool Mandatory, string? Unit, string? MinValue,
    string? MaxValue, int? Decimals, IReadOnlyList<RuleSpec> Rules, IReadOnlyList<string> OptionKeysInDisplayOrder);
