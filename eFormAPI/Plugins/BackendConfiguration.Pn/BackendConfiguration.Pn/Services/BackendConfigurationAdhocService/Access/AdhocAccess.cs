#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System.Collections.Generic;
using System.Linq;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// An actor's roles per property (spec §6.2), built by <see cref="IAdhocAccessResolver"/>. With enforcement off
/// (decision F7) every web actor is Owner everywhere, which is the behaviour before M6.
/// </summary>
public sealed class AdhocAccess
{
    private readonly IReadOnlyDictionary<int, IReadOnlyList<int>> _siteIdsByProperty;

    /// <param name="actor">The caller.</param>
    /// <param name="enforced">BackendConfigurationSettings:AdhocAccessEnforced.</param>
    /// <param name="employeePropertyIds">Properties of the actor's own sites (PropertyWorkers).</param>
    /// <param name="leaderPropertyIds">Properties of the actor's live Leder sites.</param>
    /// <param name="siteIdsByProperty">Property → the actor's sites linked to it (for R-3 stamping).</param>
    public AdhocAccess(AdhocActor actor, bool enforced, IReadOnlySet<int> employeePropertyIds,
        IReadOnlySet<int> leaderPropertyIds, IReadOnlyDictionary<int, IReadOnlyList<int>> siteIdsByProperty)
    {
        Actor = actor;
        Enforced = enforced;
        EmployeePropertyIds = employeePropertyIds;
        LeaderPropertyIds = leaderPropertyIds;
        _siteIdsByProperty = siteIdsByProperty;
        HighestRole = GlobalRole() ?? (leaderPropertyIds.Count > 0 ? AdhocRole.Leader
            : employeePropertyIds.Count > 0 ? AdhocRole.Employee : AdhocRole.None);
    }

    public AdhocActor Actor { get; }

    public bool Enforced { get; }

    public IReadOnlySet<int> EmployeePropertyIds { get; }

    public IReadOnlySet<int> LeaderPropertyIds { get; }

    public AdhocRole HighestRole { get; }

    public bool HasAnyRole => HighestRole > AdhocRole.None;

    /// <summary>Owner/WebAdhoc anywhere, or a Leader on at least one property.</summary>
    public bool IsLeaderAnywhere => HighestRole >= AdhocRole.Leader;

    /// <summary>Null = every property (Owner/WebAdhoc); otherwise the leader's properties.</summary>
    public IReadOnlySet<int>? LeaderScopePropertyIds => HighestRole >= AdhocRole.WebAdhoc ? null : LeaderPropertyIds;

    /// <summary>The highest role the actor has on <paramref name="propertyId"/>.</summary>
    public AdhocRole RoleOn(int propertyId) =>
        GlobalRole()
        ?? (LeaderPropertyIds.Contains(propertyId) ? AdhocRole.Leader
            : EmployeePropertyIds.Contains(propertyId) ? AdhocRole.Employee
            : AdhocRole.None);

    public bool IsLeaderOn(int propertyId) => RoleOn(propertyId) >= AdhocRole.Leader;

    public bool IsOwnSite(int siteId) => Actor.SiteIds.Contains(siteId);

    /// <summary>
    /// The site a write by this actor on <paramref name="propertyId"/> is stamped with; null for a User or System actor.
    /// R-3: the lowest of the actor's sites linked to the property, else the primary site. An OLD app client (no
    /// x-adhoc-client-version) gets its primary site whenever that one is linked: it only knows the worker_id
    /// GetCurrentWorker returned, and recognises its own task, comment or completion by that id alone.
    /// </summary>
    public int? StampSiteFor(int propertyId)
    {
        if (Actor.Kind != AdhocActorKind.Worker)
        {
            return null;
        }

        if (!_siteIdsByProperty.TryGetValue(propertyId, out var sites) || sites.Count == 0)
        {
            return Actor.PrimarySiteId;
        }

        var oldAppClient = Actor.Channel == AdhocChannel.App && !Actor.IsNewClient;
        return oldAppClient && Actor.PrimarySiteId is { } primary && sites.Contains(primary) ? primary : sites.Min();
    }

    /// <summary>A role that holds on every property, or null when the role depends on the property.</summary>
    private AdhocRole? GlobalRole()
    {
        if (Actor.Channel != AdhocChannel.Web)
        {
            return null;
        }

        if (!Enforced || Actor.IsTenantAdmin)
        {
            return AdhocRole.Owner;
        }

        return Actor.HasAdhocEnableClaim ? AdhocRole.WebAdhoc : null;
    }
}
