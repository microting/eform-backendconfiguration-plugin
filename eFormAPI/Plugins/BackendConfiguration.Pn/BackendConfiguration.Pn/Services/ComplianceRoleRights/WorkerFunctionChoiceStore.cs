#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceRoleRights;

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceWorkers;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The only owner of <see cref="WorkerFunctionChoice"/> (R17b): a worker's own choices, one live row per function that
/// differs from the role's standard. Only read and written while the Rolle-rettigheder switch is on.
/// </summary>
public static class WorkerFunctionChoiceStore
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The live own choices of the sites, by site and function.</summary>
    public static async Task<Dictionary<int, Dictionary<string, bool>>> LiveAsync(BackendConfigurationPnDbContext db,
        IReadOnlyCollection<int> siteIds, CancellationToken ct = default)
    {
        var ids = siteIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        return (await db.WorkerFunctionChoices.AsNoTracking()
                .Where(x => x.WorkflowState != Removed && ids.Contains(x.SiteId))
                .Select(x => new { x.SiteId, x.Function, x.Enabled })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.SiteId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(x => x.Function, x => x.Enabled));
    }

    /// <summary>
    /// Makes the worker's own choices what <paramref name="flags"/> say: a live row with the flag's value for every
    /// writable function whose flag differs from <paramref name="standard"/>, none for the others. A removed row is
    /// revived (the unique index is unfiltered); a row already right is not touched, so no version is written for it.
    /// </summary>
    public static async Task RecordAsync(BackendConfigurationPnDbContext db, int siteId,
        IReadOnlyDictionary<string, bool> flags, IReadOnlySet<string> standard, int actorId, CancellationToken ct = default)
    {
        var rows = await db.WorkerFunctionChoices.Where(x => x.SiteId == siteId)
            .ToDictionaryAsync(x => x.Function, ct).ConfigureAwait(false);
        foreach (var fn in WorkerFunctionNames.Writable)
        {
            var flag = flags[fn];
            var ownChoice = flag != standard.Contains(fn);
            rows.TryGetValue(fn, out var row);
            if (!ownChoice)
            {
                if (row is { WorkflowState: not Removed })
                {
                    row.UpdatedByUserId = actorId;
                    await row.Delete(db).ConfigureAwait(false);
                }

                continue;
            }

            if (row == null)
            {
                await new WorkerFunctionChoice
                {
                    SiteId = siteId, Function = fn, Enabled = flag, CreatedByUserId = actorId, UpdatedByUserId = actorId
                }.Create(db).ConfigureAwait(false);
                continue;
            }

            if (row.WorkflowState == Removed || row.Enabled != flag)
            {
                row.WorkflowState = Constants.WorkflowStates.Created;
                row.Enabled = flag;
                row.UpdatedByUserId = actorId;
                await row.Update(db).ConfigureAwait(false);
            }
        }
    }
}
