#nullable enable
using System.Collections.Generic;
using System.Linq;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>C1: the worker groups (SDK tag ids) that the follow-up rules of control fields name.</summary>
internal static class ControlFollowUpGroups
{
    internal static IReadOnlyList<int> TagIdsOf(IEnumerable<ControlFieldFacts> facts) =>
        facts.SelectMany(x => x.Rules)
            .Where(x => x.Action == FieldRuleAction.CreateFollowUp)
            .Select(x => RuleActionValue.TryParse(x.ActionValue, out var value) ? value.WorkerTagId : null)
            .OfType<int>()
            .Distinct()
            .ToList();
}
