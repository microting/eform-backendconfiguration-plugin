#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Access;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// "Set af" (spec §13.4): the first time a site opens a task in the app. One AdhocTaskSeen row and one Seen event per
/// (task, site); never an EditVersion bump, a status change or a Versions row (§10.4).
/// </summary>
public partial class BackendConfigurationAdhocService
{
    public async Task MarkSeen(AdhocActor actor, int taskId)
    {
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        AdhocPolicy.Require(AdhocOperation.MarkSeen, access, facts);
        AdhocTransitions.Require(AdhocTransition.MarkSeen, task);

        // K1: seen through any of the actor's sites counts, so a multi-site worker sees the task once.
        if ((await SeenTaskIds(actor, [taskId])).Count > 0)
        {
            return;
        }

        try
        {
            await AdhocWrite.InTransactionAsync(dbContext, async () =>
            {
                await new AdhocTaskSeen
                {
                    AdhocTaskId = taskId,
                    SiteId = access.StampSiteFor(task.PropertyId) ?? actor.PrimarySiteId!.Value,
                    FirstSeenAt = DateTime.UtcNow,
                }.Create(dbContext);
                await AdhocEvents.AppendAsync(dbContext, access, taskId, task.PropertyId, AdhocEventType.Seen);
            });
        }
        catch (DbUpdateException ex) when (AdhocIdempotency.IsDuplicateKey(ex))
        {
            // K3: a concurrent first call won the unique (task, site) index; its row and event are the ones kept.
            foreach (var entry in dbContext.ChangeTracker.Entries<AdhocTaskSeen>()
                         .Where(e => e.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    public async Task<IReadOnlySet<int>> SeenTaskIds(AdhocActor actor, IReadOnlyCollection<int> taskIds)
    {
        if (taskIds.Count == 0 || actor.SiteIds.Count == 0)
        {
            return new HashSet<int>();
        }

        var ids = taskIds.Distinct().ToList();
        var siteIds = actor.SiteIds.ToList();
        var seen = await dbContext.AdhocTaskSeen.AsNoTracking()
            .Where(s => ids.Contains(s.AdhocTaskId) && siteIds.Contains(s.SiteId)
                                                     && s.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(s => s.AdhocTaskId)
            .Distinct()
            .ToListAsync();
        return seen.ToHashSet();
    }
}
