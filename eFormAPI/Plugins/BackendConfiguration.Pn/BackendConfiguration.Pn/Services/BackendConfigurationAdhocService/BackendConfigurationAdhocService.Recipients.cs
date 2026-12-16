#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Access;
using Infrastructure.Helpers;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// Who a task goes to (spec §13.3): explicit sites, worker groups (live members on the task's property, D-12) and
/// "everyone on the property". One function serves validation, the event diff and the push outbox.
/// </summary>
public partial class BackendConfigurationAdhocService
{
    /// <summary>
    /// J6: (explicit sites ∪ live group members on the property ∪ every property worker when
    /// <paramref name="executionRule"/> is everyone) ∩ the live PropertyWorkers of the property, which skip
    /// TaskManagementEnabled = false while access is enforced.
    /// </summary>
    internal async Task<HashSet<int>> EffectiveRecipientsAsync(int propertyId, IReadOnlyCollection<int> siteIds,
        IReadOnlyCollection<int> groupIds, int executionRule)
    {
        var propertyWorkers = await PropertyWorkerSiteIdsAsync(propertyId);
        if (executionRule == (int)AdhocExecutionRuleValue.Everyone)
        {
            return propertyWorkers;
        }

        var recipients = siteIds.ToHashSet();
        if (groupIds.Count > 0)
        {
            recipients.UnionWith(await tagMembership.GetLiveMemberSiteIdsOnPropertyAsync(groupIds, propertyId));
        }

        recipients.IntersectWith(propertyWorkers);
        return recipients;
    }

    /// <summary>
    /// J5: at least one site or group when <paramref name="requireAny"/>; every site works on the property
    /// (TaskManagementEnabled when enforced); every group has a live member on it.
    /// </summary>
    /// <exception cref="ArgumentException">Naming the refused id.</exception>
    internal async Task ValidateRecipientsAsync(int propertyId, IReadOnlyCollection<int> siteIds,
        IReadOnlyCollection<int> groupIds, bool requireAny)
    {
        if (requireAny && siteIds.Count == 0 && groupIds.Count == 0)
        {
            throw new ArgumentException("Choose at least one worker or group.", nameof(siteIds));
        }

        if (siteIds.Count > 0)
        {
            var propertyWorkers = await PropertyWorkerSiteIdsAsync(propertyId);
            foreach (var siteId in siteIds.Where(id => !propertyWorkers.Contains(id)))
            {
                throw new ArgumentException($"Worker {siteId} cannot receive tasks on property {propertyId}.",
                    nameof(siteIds));
            }
        }

        if (groupIds.Count > 0)
        {
            var groups = await tagMembership.GetLiveMemberSiteIdsByTagOnPropertyAsync(propertyId);
            foreach (var groupId in groupIds.Where(id => !groups.TryGetValue(id, out var members) || members.Count == 0))
            {
                throw new ArgumentException($"Group {groupId} has no members on property {propertyId}.",
                    nameof(groupIds));
            }
        }
    }

    /// <summary>The live sites of the property that may receive tasks (TaskManagementEnabled when enforced).</summary>
    private async Task<HashSet<int>> PropertyWorkerSiteIdsAsync(int propertyId)
    {
        var enforced = await AdhocSettings.IsAccessEnforcedAsync(dbContext);
        return (await dbContext.PropertyWorkers.AsNoTracking()
                .Where(pw => pw.PropertyId == propertyId && pw.WorkflowState != Constants.WorkflowStates.Removed
                             && (!enforced || pw.TaskManagementEnabled != false))
                .Select(pw => pw.WorkerId)
                .ToListAsync())
            .ToHashSet();
    }

    private async Task<List<int>> LoadGroupIdsAsync(int taskId) =>
        await dbContext.AdhocTaskGroupAssignments
            .Where(g => g.AdhocTaskId == taskId && g.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(g => g.WorkerTagId)
            .OrderBy(id => id)
            .ToListAsync();

    /// <summary>
    /// Full replace of the task's groups. A removed (task, group) row is revived, so the assignment keeps one row per
    /// group. Returns (added, removed).
    /// </summary>
    private async Task<(List<int> Added, List<int> Removed)> ReconcileGroupsAsync(int taskId,
        IReadOnlyCollection<int> groupIds)
    {
        var wanted = groupIds.Distinct().ToList();
        var rows = await dbContext.AdhocTaskGroupAssignments.Where(g => g.AdhocTaskId == taskId).ToListAsync();
        var liveRows = rows.Where(r => r.WorkflowState != Constants.WorkflowStates.Removed).ToList();

        List<int> removed = [];
        foreach (var row in liveRows.Where(r => !wanted.Contains(r.WorkerTagId)))
        {
            await row.Delete(dbContext);
            removed.Add(row.WorkerTagId);
        }

        var added = wanted.Where(id => liveRows.All(r => r.WorkerTagId != id)).ToList();
        foreach (var groupId in added)
        {
            if (rows.FirstOrDefault(r => r.WorkerTagId == groupId) is { } removedRow)
            {
                removedRow.WorkflowState = Constants.WorkflowStates.Created;
                await removedRow.Update(dbContext);
            }
            else
            {
                await new AdhocTaskGroupAssignment { AdhocTaskId = taskId, WorkerTagId = groupId }.Create(dbContext);
            }
        }

        return (added, removed);
    }

    public async Task<List<AdhocGroupModel>> ListGroups(AdhocActor actor, int propertyId)
    {
        await RequirePropertyRoleAsync(actor, propertyId);

        var membersByTag = await tagMembership.GetLiveMemberSiteIdsByTagOnPropertyAsync(propertyId);
        if (membersByTag.Count == 0)
        {
            return [];
        }

        var names = await TagNamesAsync(membersByTag.Keys);
        return names
            .Select(t => new AdhocGroupModel
            {
                Id = t.Key,
                Name = t.Value,
                MemberSiteIds = membersByTag[t.Key].Order().ToList(),
            })
            .OrderBy(g => g.Name, TagNameComparer.Danish)
            .ThenBy(g => g.Id)
            .ToList();
    }

    /// <summary>SDK Tags names of the live (Created) tags among <paramref name="tagIds"/>, the GetWorkerTags rule.</summary>
    private async Task<Dictionary<int, string>> TagNamesAsync(IEnumerable<int> tagIds)
    {
        var ids = tagIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        if (core == null)
        {
            return [];
        }

        await using var sdkDbContext = core.DbContextHelper.GetDbContext();
        return await sdkDbContext.Tags.AsNoTracking()
            .Where(t => ids.Contains(t.Id) && t.WorkflowState == Constants.WorkflowStates.Created)
            .ToDictionaryAsync(t => t.Id, t => t.Name ?? "");
    }
}
