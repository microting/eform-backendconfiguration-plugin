#nullable enable

namespace BackendConfiguration.Pn.Services.SharedAreas;

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfigurationLocalizationService;
using Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Models;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// "Rename for workers" (6c, spec §6, Decided 11): after a tank is renamed on a switched-on tenant, its existing
/// planning gets what a fresh deploy (<c>CreatePlanningType2</c>) would write: the tank's folder, the da/en/de planning
/// names with their suffixes, the name tag (found or made by the Danish name; the old tag is never renamed), and, for
/// an active tank, a redeploy to the planning's live sites through <see cref="PairItemWithSiteHelper.Pair"/>, as a
/// task wizard edit does. A tank that was never planned has nothing to rename; an inactive one gets the folder and the tags (steps 1 and 3).
/// </summary>
public static class TankWorkerRename
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private static readonly (string Code, string Suffix)[] Suffixes =
        [("da", ": Flydelag"), ("en-US", ": Floating layer"), ("de-DE", ": Schwimmende Ebene")];

    public static async Task RunAsync(eFormCore.Core core, BackendConfigurationPnDbContext db,
        ItemsPlanningPnDbContext itemsPlanning, int ruleId, int userId,
        IBackendConfigurationLocalizationService? localization)
    {
        var rule = await db.AreaRules.Include(x => x.AreaRuleTranslations)
            .SingleAsync(x => x.Id == ruleId).ConfigureAwait(false);
        var arp = await db.AreaRulePlannings.Include(x => x.PlanningSites).Include(x => x.AreaRulePlanningTags)
            .Where(x => x.AreaRuleId == ruleId && x.WorkflowState != Removed)
            .OrderByDescending(x => x.Id)
            .FirstOrDefaultAsync().ConfigureAwait(false);
        if (arp is null)
        {
            return;
        }

        // An inactive tank keeps its rule planning, folder and tags but has no items planning (ItemPlanningId 0):
        // it gets the folder and the tags now, and the planning names when it is turned on again.
        var planning = arp.ItemPlanningId == 0
            ? null
            : await itemsPlanning.Plannings.Include(x => x.NameTranslations)
                .FirstOrDefaultAsync(x => x.Id == arp.ItemPlanningId && x.WorkflowState != Removed)
                .ConfigureAwait(false);

        var sdkDb = core.DbContextHelper.GetDbContext();
        var languages = await sdkDb.Languages.Where(x => Suffixes.Select(s => s.Code).Contains(x.LanguageCode))
            .ToDictionaryAsync(x => x.LanguageCode, x => x.Id).ConfigureAwait(false);
        var names = rule.AreaRuleTranslations.Where(x => x.WorkflowState != Removed)
            .GroupBy(x => x.LanguageId).ToDictionary(g => g.Key, g => g.First().Name);

        // 1. The tank's folder.
        if (arp.FolderId != 0)
        {
            var folder = await sdkDb.Folders.SingleAsync(x => x.Id == arp.FolderId).ConfigureAwait(false);
            await core.FolderUpdate(arp.FolderId,
                names.Select(x => new CommonTranslationsModel { LanguageId = x.Key, Name = x.Value, Description = "" })
                    .ToList(), folder.ParentId).ConfigureAwait(false);
        }

        // 2. The planning names, da/en/de, with the suffixes of a fresh deploy.
        foreach (var (code, suffix) in planning is null ? [] : Suffixes)
        {
            if (!languages.TryGetValue(code, out var languageId))
            {
                continue;
            }

            var name = names.GetValueOrDefault(languageId) + suffix;
            var row = planning!.NameTranslations.FirstOrDefault(x => x.LanguageId == languageId
                                                                    && x.WorkflowState != Removed);
            if (row is null)
            {
                await new PlanningNameTranslation
                {
                    PlanningId = planning!.Id, LanguageId = languageId, Name = name, CreatedByUserId = userId,
                    UpdatedByUserId = userId
                }.Create(itemsPlanning).ConfigureAwait(false);
            }
            else if (row.Name != name)
            {
                row.Name = name;
                row.UpdatedByUserId = userId;
                await row.Update(itemsPlanning).ConfigureAwait(false);
            }
        }

        // 3. The name tag, by the Danish name; the old one stays as it is.
        var danishName = languages.TryGetValue("da", out var danishId) ? names.GetValueOrDefault(danishId) : null;
        if (!string.IsNullOrEmpty(danishName))
        {
            var tag = await itemsPlanning.PlanningTags.FirstOrDefaultAsync(x => x.Name == danishName)
                .ConfigureAwait(false);
            if (tag is null)
            {
                tag = new PlanningTag { Name = danishName, CreatedByUserId = userId, UpdatedByUserId = userId };
                await tag.Create(itemsPlanning).ConfigureAwait(false);
            }

            var oldTagId = arp.ItemPlanningTagId;
            if (oldTagId != tag.Id)
            {
                foreach (var link in arp.AreaRulePlanningTags.Where(x => x.WorkflowState != Removed
                                                                         && x.ItemPlanningTagId == oldTagId))
                {
                    link.ItemPlanningTagId = tag.Id;
                    await link.Update(db).ConfigureAwait(false);
                }

                arp.ItemPlanningTagId = tag.Id;
                await arp.Update(db).ConfigureAwait(false);
            }

            if (planning is not null && planning.ReportGroupPlanningTagId != tag.Id)
            {
                planning.ReportGroupPlanningTagId = tag.Id;
                await planning.Update(itemsPlanning).ConfigureAwait(false);
            }
        }

        // 4. The device, for an active tank: each open case is redeployed with the new name.
        if (arp.Status && planning is not null)
        {
            await PairItemWithSiteHelper.Pair(
                arp.PlanningSites.Where(x => x.WorkflowState != Removed).Select(x => x.SiteId).ToList(),
                planning.RelatedEFormId, planning.Id, arp.FolderId, core, itemsPlanning,
                arp.UseStartDateAsStartOfPeriod, localization).ConfigureAwait(false);
        }
    }
}
