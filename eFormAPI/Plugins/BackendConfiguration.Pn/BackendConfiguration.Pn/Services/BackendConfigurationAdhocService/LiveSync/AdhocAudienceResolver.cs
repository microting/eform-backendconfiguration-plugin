#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Access;
using ArchiveAccess;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using WorkerTagMembership;

/// <summary>
/// The App branch of <c>VisibleTasksAsync</c> inverted. For a task on property p with W = the sites holding the app's
/// Employee-or-higher role on p (<see cref="AdhocPropertyWorkers.AppRoleSiteIdsAsync"/>), the audience is W ∩ (W when
/// the rule is everyone ∪ explicit sites ∪ live group members on p ∪ the creator's site ∪, for a web-created task, the
/// live sites of the creating login). The last term is
/// there because the app actor carries its login's user id (<see cref="AdhocActorResolver.ResolveGrpcAsync"/>), so a
/// worker sees what its login created on the web.
/// </summary>
public sealed class AdhocAudienceResolver(
    BackendConfigurationPnDbContext db,
    IWorkerTagMembershipService tagMembership,
    IEFormCoreService coreHelper,
    BaseDbContext baseDb) : IAdhocAudienceResolver
{
    private const int EveryoneRule = 1;

    public async Task<IReadOnlyDictionary<int, AdhocAudience>> ResolveAsync(IReadOnlyCollection<int> taskIds,
        CancellationToken ct = default)
    {
        var ids = taskIds.Distinct().ToList();
        var result = new Dictionary<int, AdhocAudience>();
        if (ids.Count == 0)
        {
            return result;
        }

        var removed = Constants.WorkflowStates.Removed;
        // Every query here (and in AdhocPropertyWorkers) must stay AsNoTracking: this resolver shares the write's
        // scoped DbContext, so a tracked entity would leak into the write's change tracker and its SaveChanges.
        var tasks = await db.AdhocTasks.AsNoTracking()
            .Where(t => ids.Contains(t.Id))
            .Select(t => new
            {
                t.Id, t.PropertyId, t.WorkflowState, t.ExecutionRule, t.CreatedByKind, t.CreatedByWorkerId,
                t.CreatedByEformUserId,
            })
            .ToListAsync(ct);
        var live = tasks.Where(t => t.WorkflowState != removed).ToList();
        foreach (var task in tasks.Where(t => t.WorkflowState == removed))
        {
            result[task.Id] = new AdhocAudience(task.Id, task.PropertyId, new HashSet<int>());
        }

        if (live.Count == 0)
        {
            return result;
        }

        var liveIds = live.Select(t => t.Id).ToList();
        var assigned = (await db.AdhocTaskAssignments.AsNoTracking()
                .Where(a => liveIds.Contains(a.AdhocTaskId) && a.WorkflowState != removed)
                .Select(a => new { a.AdhocTaskId, a.WorkerId })
                .ToListAsync(ct))
            .ToLookup(a => a.AdhocTaskId, a => a.WorkerId);
        var groups = (await db.AdhocTaskGroupAssignments.AsNoTracking()
                .Where(g => liveIds.Contains(g.AdhocTaskId) && g.WorkflowState != removed)
                .Select(g => new { g.AdhocTaskId, g.WorkerTagId })
                .ToListAsync(ct))
            .ToLookup(g => g.AdhocTaskId, g => g.WorkerTagId);
        var userSites = await LiveSitesOfUsersAsync(
            live.Where(t => t.CreatedByKind == AdhocActorKind.User && t.CreatedByEformUserId != null)
                .Select(t => t.CreatedByEformUserId!.Value).Distinct().ToList(), ct);

        var workersByProperty = new Dictionary<int, HashSet<int>>();
        foreach (var task in live)
        {
            if (!workersByProperty.TryGetValue(task.PropertyId, out var workers))
            {
                workers = await AdhocPropertyWorkers.AppRoleSiteIdsAsync(db, task.PropertyId, ct);
                workersByProperty[task.PropertyId] = workers;
            }

            HashSet<int> sites;
            if (task.ExecutionRule == EveryoneRule)
            {
                sites = [..workers];
            }
            else
            {
                sites = [..assigned[task.Id]];
                var tagIds = groups[task.Id].ToList();
                if (tagIds.Count > 0)
                {
                    sites.UnionWith(await tagMembership.GetLiveMemberSiteIdsOnPropertyAsync(tagIds, task.PropertyId,
                        ct));
                }

                if (task.CreatedByKind == AdhocActorKind.Worker)
                {
                    sites.Add(task.CreatedByWorkerId);
                }
                else if (task.CreatedByKind == AdhocActorKind.User && task.CreatedByEformUserId is { } userId
                                                                    && userSites.TryGetValue(userId, out var own))
                {
                    sites.UnionWith(own);
                }

                sites.IntersectWith(workers);
            }

            result[task.Id] = new AdhocAudience(task.Id, task.PropertyId, sites);
        }

        return result;
    }

    /// <summary>The live SDK sites of each eForm login, the path the actor resolver takes (e-mail, then CallerSites).</summary>
    private async Task<Dictionary<int, IReadOnlyList<int>>> LiveSitesOfUsersAsync(List<int> userIds,
        CancellationToken ct)
    {
        var result = new Dictionary<int, IReadOnlyList<int>>();
        if (userIds.Count == 0)
        {
            return result;
        }

        // No tracking, as above: BaseDbContext is the request's scoped one too.
        var emails = (await baseDb.Users.AsNoTracking()
                .Where(u => userIds.Contains(u.Id))
                .Select(u => new { u.Id, u.Email })
                .ToListAsync(ct))
            .Where(u => !string.IsNullOrWhiteSpace(u.Email))
            .ToList();
        if (emails.Count == 0)
        {
            return result;
        }

        var core = await coreHelper.GetCore();
        if (core == null)
        {
            return result;
        }

        await using var sdk = core.DbContextHelper.GetDbContext();
        foreach (var user in emails)
        {
            result[user.Id] = (await CallerSites.ResolveAsync(sdk, user.Email!)).LiveSiteIds;
        }

        return result;
    }
}
