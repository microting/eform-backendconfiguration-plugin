#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System.Collections.Generic;
using System.Linq;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// Who is calling (spec §6.1), resolved once per request at the edge by <see cref="IAdhocActorResolver"/> and passed
/// into every <see cref="IBackendConfigurationAdhocService"/> method. What the actor may do is decided by
/// <see cref="AdhocAccess"/> + <see cref="AdhocPolicy"/>, never by the actor alone.
/// </summary>
/// <param name="Kind">Worker when <paramref name="SiteIds"/> is non-empty, User for a web user without a site, System.</param>
/// <param name="SiteIds">All live SDK sites of the caller, ascending; empty for User/System.</param>
/// <param name="PrimarySiteId">gRPC: GrpcSiteResolver's site (decision F3); web: the lowest site, or null.</param>
/// <param name="UserId">The eForm user id (web and gRPC logins); null for System.</param>
/// <param name="Name">Display-name snapshot written onto rows this actor stamps. Never the synthetic phone address.</param>
/// <param name="Channel">Where the call came from.</param>
/// <param name="IsTenantAdmin">JWT admin role or BackendConfigurationAssignmentWorkerServiceHelper.IsAdminAsync.</param>
/// <param name="HasAdhocEnableClaim">The web user holds the adhoc_enable claim; always false on the App channel.</param>
/// <param name="ClientVersion">gRPC metadata x-adhoc-client-version; null = an old client.</param>
public sealed record AdhocActor(
    AdhocActorKind Kind,
    IReadOnlyList<int> SiteIds,
    int? PrimarySiteId,
    int? UserId,
    string Name,
    AdhocChannel Channel,
    bool IsTenantAdmin,
    bool HasAdhocEnableClaim,
    string? ClientVersion)
{
    public bool IsNewClient => ClientVersion != null;

    /// <summary>A worker calling over gRPC. <paramref name="siteId"/> is the primary site and always among the sites.</summary>
    public static AdhocActor AppWorker(int siteId, string name = "", string? clientVersion = null,
        IReadOnlyList<int>? allSiteIds = null) =>
        new(AdhocActorKind.Worker, Sorted((allSiteIds ?? []).Append(siteId)), siteId, null, name, AdhocChannel.App,
            false, false, clientVersion);

    /// <summary>A web user; a Worker when the login has live sites, otherwise a User.</summary>
    public static AdhocActor WebUser(int userId, string name, bool isTenantAdmin, bool hasAdhocEnableClaim,
        IReadOnlyList<int>? siteIds = null)
    {
        var sites = Sorted(siteIds ?? []);
        return new AdhocActor(sites.Count > 0 ? AdhocActorKind.Worker : AdhocActorKind.User, sites,
            sites.Count > 0 ? sites[0] : null, userId, name, AdhocChannel.Web, isTenantAdmin, hasAdhocEnableClaim,
            null);
    }

    public static AdhocActor System(string name) =>
        new(AdhocActorKind.System, [], null, null, name, AdhocChannel.System, false, false, null);

    private static IReadOnlyList<int> Sorted(IEnumerable<int> ids) => ids.Distinct().Order().ToList();
}
