#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System.Security.Claims;
using System.Threading.Tasks;
using Access;
using Hubs;
using Infrastructure.Helpers;
using Microting.EformAngularFrontendBase.Infrastructure.Const;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// The adhoc rule of <c>JoinAdhocProperty</c>, exactly when the web adhoc page's REST endpoints would serve the same
/// login: first <c>AdhocController</c>'s policy (the backend-configuration plugin permission claim; the host's policy
/// is <c>RequireClaim(name, "true")</c>, no role bypass), so with enforcement off the Owner fallback never admits an
/// app-only worker. Then the web actor the REST endpoints would resolve for the same login
/// (<see cref="AdhocActorResolver.BuildWebActor"/>: the token's admin role and adhoc_enable claim, the database admin
/// rule, the login's live sites) must hold an adhoc role, and the property must be one of
/// <c>AdhocMeModel.PropertyIds</c> (<see cref="AdhocMeProperties"/>). Hints carry ids only, but they still tell which
/// tasks change, so the rule is the same as reading the property's tasks.
/// </summary>
public sealed class AdhocLivePropertyAccess(
    IAdhocAccessResolver accessResolver,
    BackendConfigurationPnDbContext db,
    BaseDbContext baseDbContext,
    ILiveCallerSites callerSites) : ILiveAdhocPropertyAccess
{
    public async Task<bool> CanJoinAdhocPropertyAsync(LiveCaller caller, ClaimsPrincipal principal, int propertyId)
    {
        if (!principal.HasClaim(BackendConfigurationClaims.AccessBackendConfigurationPlugin, AuthConsts.ClaimDefaultValue))
        {
            return false;
        }

        var sites = await callerSites.GetLiveSiteIdsAsync(caller.UserId);
        var isAdmin = principal.IsInRole(EformRole.Admin)
                      || await BackendConfigurationAssignmentWorkerServiceHelper.IsAdminAsync(baseDbContext, caller.UserId);
        var actor = AdhocActorResolver.BuildWebActor(principal, caller.UserId, "", sites, isAdmin);
        var access = await accessResolver.ResolveAsync(actor);
        return access.HasAnyRole && (await AdhocMeProperties.IdsAsync(db, access)).Contains(propertyId);
    }
}
