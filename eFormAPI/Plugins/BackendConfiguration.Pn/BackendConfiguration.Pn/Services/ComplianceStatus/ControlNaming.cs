#nullable enable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceStatus;

/// <summary>
/// How part 4 names a control: the live task's Danish name, else the name written on the link. Shared by the Status
/// tab and "Udfør fra kontoret", so a control has the same name in both.
/// </summary>
internal static class ControlNaming
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The control's name from the task's Danish name (null when the task or its text is missing).</summary>
    internal static string Pick(string? taskName, string? writtenName) =>
        string.IsNullOrEmpty(taskName) ? writtenName ?? "" : taskName;

    /// <summary>
    /// The control's name of <paramref name="link"/>: its live task's Danish name, else the name written on the link
    /// (<see cref="Pick"/>).
    /// </summary>
    internal static async Task<string> NameAsync(BackendConfigurationPnDbContext db, ControlTaskLink link,
        int danishId, CancellationToken ct)
    {
        var taskName = link.AreaRulePlanningId == 0
            ? null
            : await (from task in db.AreaRulePlannings.AsNoTracking()
                     join text in db.AreaRuleTranslations.AsNoTracking() on task.AreaRuleId equals text.AreaRuleId
                     where task.Id == link.AreaRulePlanningId && task.WorkflowState != Removed
                           && text.LanguageId == danishId && text.WorkflowState != Removed
                     select text.Name)
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return Pick(taskName, link.WrittenName);
    }

    /// <summary>The SDK id of Danish (0 when the tenant has no Danish language row).</summary>
    internal static Task<int> DanishLanguageIdAsync(MicrotingDbContext sdk, CancellationToken ct) =>
        sdk.Languages.AsNoTracking().Where(x => x.LanguageCode == "da").Select(x => x.Id).FirstOrDefaultAsync(ct);
}
