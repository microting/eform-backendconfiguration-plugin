#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Rules;

using System.Threading.Tasks;
using Access;
using Infrastructure.Models.Adhoc;

/// <summary>The Regler tab's reads and writes of the submit_only rule (spec §9, §17.1).</summary>
public interface IAdhocRuleService
{
    /// <summary>The rule (a missing row reads as off, for everyone, without writing); needs ReadRules.</summary>
    Task<AdhocRuleModel> GetSubmitOnlyAsync(AdhocActor actor);

    /// <summary>
    /// Sets the rule (J15); needs WriteRules. Enabled with neither AppliesToAll nor groups is refused
    /// (<see cref="System.ArgumentException"/>).
    /// </summary>
    Task<AdhocRuleModel> UpdateSubmitOnlyAsync(AdhocActor actor, AdhocRuleUpdateModel model);
}
