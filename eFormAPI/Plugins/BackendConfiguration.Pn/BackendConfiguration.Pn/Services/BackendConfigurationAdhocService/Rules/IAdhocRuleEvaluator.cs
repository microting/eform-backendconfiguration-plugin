#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Rules;

using System.Threading;
using System.Threading.Tasks;
using Access;

/// <summary>Decides whether the "Medarbejdere sender kun opgaver ind" rule locks an actor (spec §9.2).</summary>
public interface IAdhocRuleEvaluator
{
    /// <summary>
    /// J1: the submit_only rule is enabled, the actor is below Leader on <paramref name="propertyId"/>, and the rule
    /// applies to everyone or to a group one of the actor's sites is a live member of on that property. A missing or
    /// removed rule row is unlocked.
    /// </summary>
    Task<bool> IsLockedAsync(AdhocAccess access, int propertyId, CancellationToken ct = default);
}
