#nullable enable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets;

/// <summary>Whether a template is in use: part of a live set, or behind a control that is not closed.</summary>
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
}
