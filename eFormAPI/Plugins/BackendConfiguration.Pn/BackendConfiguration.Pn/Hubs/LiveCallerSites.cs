#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ArchiveAccess;
using Microsoft.EntityFrameworkCore;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.eFormApi.BasePn.Abstractions;

namespace BackendConfiguration.Pn.Hubs;

/// <summary>The live SDK sites of a login, for the hub's adhoc joins (faked in the hub tests).</summary>
public interface ILiveCallerSites
{
    /// <summary>Every live site of the login; empty when it has none (or no e-mail).</summary>
    Task<IReadOnlyList<int>> GetLiveSiteIdsAsync(int userId);
}

/// <summary>
/// The same rule as the adhoc actor resolver (<c>AdhocActorResolver.LiveSitesOfCurrentUserAsync</c>): the login's
/// e-mail, then <see cref="CallerSites.ResolveAsync"/>'s live sites. A login whose workers are all resigned has none.
/// </summary>
public class LiveCallerSites(BaseDbContext baseDbContext, IEFormCoreService coreHelper) : ILiveCallerSites
{
    public async Task<IReadOnlyList<int>> GetLiveSiteIdsAsync(int userId)
    {
        var email = await baseDbContext.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.Email)
            .FirstOrDefaultAsync().ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(email))
        {
            return [];
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        return (await CallerSites.ResolveAsync(sdk, email).ConfigureAwait(false)).LiveSiteIds;
    }
}
