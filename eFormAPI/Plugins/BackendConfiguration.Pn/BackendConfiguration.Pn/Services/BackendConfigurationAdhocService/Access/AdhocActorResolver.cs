#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ArchiveAccess;
using GrpcServices;
using global::Grpc.Core;
using Infrastructure.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.EformAngularFrontendBase.Infrastructure.Const;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.eFormApi.BasePn.Abstractions;

/// <summary>
/// REST: the login (<see cref="IUserService"/>) and the live sites its e-mail resolves to (<see cref="CallerSites"/>).
/// gRPC: <see cref="IGrpcSiteResolver"/>'s site as the primary one (decision F3, so GetCurrentWorker.worker_id stays
/// what old clients saw) plus every other live site of the login. Names come from SDK Sites.Name, or the login's full
/// name for a web user without a site, so the synthetic phone address is never a name (O-5).
/// </summary>
public sealed class AdhocActorResolver(
    IUserService userService,
    IEFormCoreService coreHelper,
    IGrpcSiteResolver siteResolver,
    BaseDbContext baseDbContext,
    IHttpContextAccessor httpContextAccessor,
    ILogger<AdhocActorResolver> logger) : IAdhocActorResolver
{
    public const string AdhocEnableClaim = "adhoc_enable";
    public const string ClientVersionHeader = "x-adhoc-client-version";
    public const string NoSiteDetail = "Caller has no resolvable SDK worker/site identity.";

    // The access filter and the action resolve the same request: once per scope (a failed lookup stays failed).
    private Task<AdhocActor>? _web;

    public Task<AdhocActor> ResolveWebAsync() => _web ??= ResolveWebCoreAsync();

    private async Task<AdhocActor> ResolveWebCoreAsync()
    {
        var userId = userService.UserId;
        var sites = await LiveSitesOfCurrentUserAsync();
        var isAdmin = userService.IsAdmin()
                      || await BackendConfigurationAssignmentWorkerServiceHelper.IsAdminAsync(baseDbContext, userId);
        var hasClaim = httpContextAccessor.HttpContext?.User.HasClaim(AdhocEnableClaim, AuthConsts.ClaimDefaultValue)
                       ?? false;

        var name = sites.Count > 0 ? await SiteNameAsync(sites.Min()) : "";
        if (string.IsNullOrWhiteSpace(name))
        {
            name = await userService.GetCurrentUserFullName() ?? "";
        }

        return AdhocActor.WebUser(userId, name.Trim(), isAdmin, hasClaim, sites);
    }

    public async Task<AdhocActor> ResolveGrpcAsync(ServerCallContext context)
    {
        var primary = await siteResolver.GetSdkSiteIdAsync();
        if (primary == 0)
        {
            logger.LogWarning("AdhocGrpcService: no resolvable SDK worker/site identity for the caller.");
            throw new RpcException(new Status(StatusCode.Unauthenticated, NoSiteDetail));
        }

        var sites = await LiveSitesOfCurrentUserAsync();
        var name = await siteResolver.GetDisplayNameAsync(primary);
        var version = context.RequestHeaders?.Get(ClientVersionHeader)?.Value;
        var userId = userService.UserId;

        return AdhocActor.AppWorker(primary, name ?? "", string.IsNullOrWhiteSpace(version) ? null : version.Trim(),
            sites) with
        {
            UserId = userId > 0 ? userId : null,
            IsTenantAdmin = userService.IsAdmin(),
        };
    }

    private async Task<IReadOnlyList<int>> LiveSitesOfCurrentUserAsync()
    {
        var user = await userService.GetCurrentUserAsync();
        if (string.IsNullOrWhiteSpace(user?.Email))
        {
            return [];
        }

        var core = await coreHelper.GetCore();
        await using var sdk = core.DbContextHelper.GetDbContext();
        return (await CallerSites.ResolveAsync(sdk, user.Email)).LiveSiteIds;
    }

    private async Task<string> SiteNameAsync(int siteId)
    {
        var core = await coreHelper.GetCore();
        await using var sdk = core.DbContextHelper.GetDbContext();
        return await sdk.Sites.AsNoTracking().Where(s => s.Id == siteId).Select(s => s.Name).FirstOrDefaultAsync()
               ?? "";
    }
}
