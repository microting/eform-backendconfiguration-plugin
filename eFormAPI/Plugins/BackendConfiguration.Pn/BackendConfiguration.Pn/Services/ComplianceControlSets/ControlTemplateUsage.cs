#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets;

/// <summary>
/// Whether a template is in use: part of a live set, or behind a control that is not closed; and on which properties
/// ("Bruges på N ejendomme").
/// </summary>
internal static class ControlTemplateUsage
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>A live row of a live set names the template.</summary>
    internal static Task<bool> IsInSetAsync(BackendConfigurationPnDbContext db, int controlTemplateId,
        CancellationToken ct) =>
        db.ControlSetTemplates.AsNoTracking()
            .Where(x => x.ControlTemplateId == controlTemplateId && x.WorkflowState != Removed)
            .AnyAsync(x => db.ControlSets.Any(s => s.Id == x.ControlSetId && s.WorkflowState != Removed), ct);

    /// <summary>A live control task link of the template whose state is not Closed.</summary>
    internal static Task<bool> HasLiveLinkAsync(BackendConfigurationPnDbContext db, int controlTemplateId,
        CancellationToken ct) =>
        db.ControlTaskLinks.AsNoTracking()
            .AnyAsync(x => x.ControlTemplateId == controlTemplateId && x.WorkflowState != Removed &&
                           x.State != ControlState.Closed, ct);

    /// <summary>A live placement of the template (a Logbook), on any property (L3).</summary>
    internal static Task<bool> IsPlacedAsync(BackendConfigurationPnDbContext db, int controlTemplateId,
        CancellationToken ct) =>
        db.LogbookPlacements.AsNoTracking()
            .AnyAsync(x => x.ControlTemplateId == controlTemplateId && x.WorkflowState != Removed, ct);

    /// <summary>Any logbook entry of the template, removed or not (L3): an entry never goes away for the lock.</summary>
    internal static Task<bool> HasEntriesAsync(BackendConfigurationPnDbContext db, int controlTemplateId,
        CancellationToken ct) =>
        db.LogbookEntries.AsNoTracking().AnyAsync(x => x.ControlTemplateId == controlTemplateId, ct);

    /// <summary>
    /// Per template: the live properties with a live control of it that is not Closed, each with whether it has live
    /// own points for the template ("· M med egne punkter"). Templates on no property are left out.
    /// </summary>
    internal static async Task<Dictionary<int, List<(int PropertyId, bool HasOwnPoints)>>> PropertiesAsync(
        BackendConfigurationPnDbContext db, IReadOnlyCollection<int> controlTemplateIds, CancellationToken ct)
    {
        var used = await db.ControlTaskLinks.AsNoTracking()
            .Where(x => controlTemplateIds.Contains(x.ControlTemplateId) && x.WorkflowState != Removed &&
                        x.State != ControlState.Closed &&
                        db.Properties.Any(p => p.Id == x.PropertyId && p.WorkflowState != Removed))
            .Select(x => new { x.ControlTemplateId, x.PropertyId })
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        // A Logbook is "used" where it is placed (SK6); only Logbooks have placements.
        var placed = await db.LogbookPlacements.AsNoTracking()
            .Where(x => controlTemplateIds.Contains(x.ControlTemplateId) && x.WorkflowState != Removed &&
                        db.Properties.Any(p => p.Id == x.PropertyId && p.WorkflowState != Removed))
            .Select(x => new { x.ControlTemplateId, x.PropertyId })
            .ToListAsync(ct).ConfigureAwait(false);
        used = used.Concat(placed).Distinct().ToList();
        if (used.Count == 0)
        {
            return new Dictionary<int, List<(int, bool)>>();
        }

        var own = (await db.ControlOwnPointForms.AsNoTracking()
                .Where(x => controlTemplateIds.Contains(x.ForControlTemplateId) && x.WorkflowState != Removed)
                .Select(x => new { x.ForControlTemplateId, x.PropertyId })
                .Distinct()
                .ToListAsync(ct).ConfigureAwait(false))
            .Select(x => (x.ForControlTemplateId, x.PropertyId))
            .ToHashSet();
        return used.GroupBy(x => x.ControlTemplateId)
            .ToDictionary(g => g.Key,
                g => g.Select(x => (x.PropertyId, own.Contains((x.ControlTemplateId, x.PropertyId)))).ToList());
    }
}
