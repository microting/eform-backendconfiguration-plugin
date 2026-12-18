#nullable enable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>
/// The rename a rollout gives a control task, on a run (NotStarted) and on "Anvend" (Running or Paused): the Danish
/// name only, through today's task-list rail (the task's update model and <c>UpdateTask</c>); every other language's
/// name and every description stay as they are.
/// </summary>
internal static class ControlTaskRename
{
    /// <summary>The rail's answer; null when the task has no update model (it is gone).</summary>
    internal static async Task<OperationResult?> RenameDanishAsync(IControlTaskUpdateModelSource updateModels,
        IBackendConfigurationCalendarService calendarService, IEFormCoreService coreHelper, int areaRulePlanningId,
        string danishName, CancellationToken ct)
    {
        var update = await updateModels.BuildUpdateModelAsync(areaRulePlanningId).ConfigureAwait(false);
        if (update == null)
        {
            return null;
        }

        var danishLanguageId = await DanishLanguageIdAsync(coreHelper, ct).ConfigureAwait(false);
        var row = update.Translates.FirstOrDefault(x => x.LanguageId == danishLanguageId);
        if (row == null)
        {
            update.Translates.Add(new CommonTranslationsModel
            {
                LanguageId = danishLanguageId, Name = danishName, Description = string.Empty
            });
        }
        else
        {
            row.Name = danishName;
        }

        return await calendarService.UpdateTask(update).ConfigureAwait(false);
    }

    /// <summary>The SDK id of Danish, the language a rollout names its controls in.</summary>
    internal static async Task<int> DanishLanguageIdAsync(IEFormCoreService coreHelper, CancellationToken ct)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        return await sdk.Languages.AsNoTracking().Where(x => x.LanguageCode == "da").Select(x => x.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }
}
