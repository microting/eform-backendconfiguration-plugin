#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceCleanup;

/// <summary>The forms the plugin's report pickers leave out: template forms, unless a control still has a task of one.</summary>
internal static class ControlReportForms
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>
    /// The form of every live control link whose task is still live (a closed control's task stays, so its form counts).
    /// </summary>
    internal static async Task<HashSet<int>> InUseByLiveControlsAsync(BackendConfigurationPnDbContext db, CancellationToken ct) =>
        (await db.ControlTaskLinks.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.AreaRulePlanningId > 0 && x.WrittenCheckListId > 0)
            .Where(x => db.AreaRulePlannings.Any(a => a.Id == x.AreaRulePlanningId && a.WorkflowState != Removed))
            .Select(x => x.WrittenCheckListId)
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false)).ToHashSet();

    /// <summary>
    /// The form ids a picker leaves out. The link query runs only when there are template forms at all, so a tenant
    /// without any has one extra read of an empty table and nothing else.
    /// </summary>
    internal static async Task<HashSet<int>> ExcludedAsync(BackendConfigurationPnDbContext db, CancellationToken ct)
    {
        var templateForms = await ControlTemplateCheckLists.ReadAsync(db, ct).ConfigureAwait(false);
        if (templateForms.Count == 0)
        {
            return templateForms;
        }

        templateForms.ExceptWith(await InUseByLiveControlsAsync(db, ct).ConfigureAwait(false));
        return templateForms;
    }
}
