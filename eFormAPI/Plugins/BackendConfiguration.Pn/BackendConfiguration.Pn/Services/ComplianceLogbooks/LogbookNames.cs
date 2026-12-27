#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceLogbooks;

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eFormApi.BasePn.Abstractions;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>A logbook's name and description: its form's texts (CheckListTranslations), as a template's are.</summary>
internal static class LogbookNames
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The Danish name of each form.</summary>
    internal static async Task<Dictionary<int, string>> DanishAsync(IEFormCoreService coreHelper,
        IReadOnlyCollection<int> checkListIds, CancellationToken ct)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var danishId = await ComplianceStatus.ControlNaming.DanishLanguageIdAsync(sdk, ct).ConfigureAwait(false);
        return (await TextsAsync(sdk, checkListIds, [danishId], ct).ConfigureAwait(false))
            .ToDictionary(x => x.Key, x => x.Value.Name);
    }

    /// <summary>
    /// The name and description of each form in the first of <paramref name="languageIds"/> that has a name.
    /// </summary>
    internal static async Task<Dictionary<int, (string Name, string Description)>> TextsAsync(MicrotingDbContext sdk,
        IReadOnlyCollection<int> checkListIds, IReadOnlyList<int> languageIds, CancellationToken ct)
    {
        var rows = await sdk.CheckListTranslations.AsNoTracking()
            .Where(x => checkListIds.Contains(x.CheckListId) && languageIds.Contains(x.LanguageId) &&
                        x.WorkflowState != Removed)
            .OrderBy(x => x.Id)
            .Select(x => new { x.CheckListId, x.LanguageId, x.Text, x.Description })
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.GroupBy(x => x.CheckListId).ToDictionary(g => g.Key, g =>
        {
            var pick = languageIds.Select(l => g.FirstOrDefault(x => x.LanguageId == l && !string.IsNullOrEmpty(x.Text)))
                .FirstOrDefault(x => x != null) ?? g.First();
            return (pick.Text ?? string.Empty, pick.Description ?? string.Empty);
        });
    }
}
