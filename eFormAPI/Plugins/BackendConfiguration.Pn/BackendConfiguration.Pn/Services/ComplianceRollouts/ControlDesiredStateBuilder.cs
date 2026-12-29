#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>
/// Works out the controls a rollout wants on one property: for each live template of the set in order, for each
/// place it applies to (the property itself, or each live Compliance place of the kind), with the rhythm from the
/// template's live fields (C9) and the property's group. A rollout with a plan per task (E2,
/// <see cref="ControlRolloutTemplate"/>) gives each task its own group and planned start date; a planned group with no
/// live member on the property makes the control unassigned there (group 0, "Ikke tildelt"). Reads only.
/// </summary>
internal sealed partial class ControlDesiredStateBuilder(BackendConfigurationPnDbContext dbContext, IEFormCoreService coreHelper,
    IWorkerTagMembershipService membership)
{
    private const string Removed = Constants.WorkflowStates.Removed;

    internal async Task<IReadOnlyList<DesiredControl>> BuildAsync(ControlRollout rollout, int propertyId,
        CancellationToken ct)
    {
        // Microting's locked Miljøtilsyn, on a property set up in its steps, is built from its setup (E4). On any other
        // property it is a plain run: only the first version's rows, so a row a later version adds stays off until it
        // is ticked in step 1. All else as before.
        var plainMiljoetilsyn = await IsMiljoetilsynAsync(rollout, ct).ConfigureAwait(false);
        if (plainMiljoetilsyn && await IsSetUpInStepsAsync(rollout, propertyId, ct).ConfigureAwait(false))
        {
            return await BuildMiljoetilsynAsync(rollout, propertyId, ct).ConfigureAwait(false);
        }

        var ownGroup = await dbContext.ControlRolloutProperties.AsNoTracking()
            .Where(x => x.ControlRolloutId == rollout.Id && x.PropertyId == propertyId && x.WorkflowState != Removed)
            .Select(x => x.WorkerTagId)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var group = ownGroup ?? rollout.DefaultWorkerTagId;
        var plan = await PlanOfAsync(dbContext, rollout.Id, ct).ConfigureAwait(false);
        var hasMembers = new Dictionary<int, bool>();

        var rows = await (from row in dbContext.ControlSetTemplates.AsNoTracking()
                          join template in dbContext.ControlTemplates.AsNoTracking()
                              on row.ControlTemplateId equals template.Id
                          where row.ControlSetId == rollout.ControlSetId && row.WorkflowState != Removed
                                && template.WorkflowState != Removed
                                // Only a scheduled control is ever rolled out (a set holds no other type).
                                && template.Type == ControlTemplateType.ScheduledControl
                                && (!plainMiljoetilsyn || row.AddedInVersion == null
                                                       || row.AddedInVersion <= PlainRunVersion)
                          orderby row.SortOrder, row.Id
                          select new
                          {
                              row.Id, row.ControlTemplateId, row.AppliesTo, row.FallbackRepeatType, row.FallbackRepeatEvery,
                              template.CheckListId
                          })
            .ToListAsync(ct).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return [];
        }

        var facts = await TemplateFactsAsync(rows.Select(x => (x.ControlTemplateId, x.CheckListId)).Distinct().ToList(),
            ct).ConfigureAwait(false);
        var locations = new ComplianceLocationService(dbContext);
        var placesOf = new Dictionary<PropertyLocationKind, IReadOnlyList<PropertyLocation>>();

        var desired = new List<DesiredControl>();
        foreach (var row in rows)
        {
            var fact = facts[row.ControlTemplateId];
            var rhythm = ControlRhythmCalculator.Compute(fact.Fields, row.FallbackRepeatType, row.FallbackRepeatEvery);
            var (rowGroup, plannedStart) = (group, (DateTime?)null);
            if (plan.Count > 0)
            {
                var planned = plan.GetValueOrDefault(row.Id);
                rowGroup = planned?.WorkerTagId ?? group;
                plannedStart = planned?.StartDate;
                if (rowGroup > 0)
                {
                    if (!hasMembers.TryGetValue(rowGroup, out var members))
                    {
                        members = (await membership.GetLiveMemberSiteIdsOnPropertyAsync([rowGroup], propertyId, ct)
                            .ConfigureAwait(false)).Count > 0;
                        hasMembers[rowGroup] = members;
                    }

                    rowGroup = members ? rowGroup : 0;
                }
            }

            IReadOnlyList<PropertyLocation?> places = [null];
            if (KindOf(row.AppliesTo) is { } kind)
            {
                if (!placesOf.TryGetValue(kind, out var found))
                {
                    found = await locations.GetComplianceLocationsAsync(propertyId, kind, ct).ConfigureAwait(false);
                    placesOf[kind] = found;
                }

                places = found;
            }

            foreach (var place in places)
            {
                var names = ControlNames.Build(fact.Names, place?.Name);
                var danish = names.FirstOrDefault(x => x.LanguageId == fact.DanishLanguageId)?.Name
                             ?? names.FirstOrDefault()?.Name ?? string.Empty;
                var ownPointsDanish = ControlNames.Build(fact.Names.Where(x => x.LanguageId == fact.DanishLanguageId)
                    .ToList(), place?.Name, ControlNames.OwnPointsSuffix).FirstOrDefault()?.Name;
                desired.Add(new DesiredControl(propertyId, row.ControlTemplateId, place?.Id, place?.Id ?? 0,
                    ControlTaskPart.Main, row.CheckListId, names, danish, rhythm.Rhythm, rhythm.SkipReason, rowGroup,
                    ownPointsDanish, plannedStart));
            }
        }

        return desired;
    }

    /// <summary>
    /// The rollout's live plan per task, by set row; empty for a rollout saved without one (the one-step rollout of
    /// before E2), which keeps one start date and group for all and refuses a group without members.
    /// </summary>
    internal static async Task<Dictionary<int, ControlRolloutTemplate>> PlanOfAsync(
        BackendConfigurationPnDbContext dbContext, int rolloutId, CancellationToken ct) =>
        await dbContext.ControlRolloutTemplates.AsNoTracking()
            .Where(x => x.ControlRolloutId == rolloutId && x.WorkflowState != Removed)
            .ToDictionaryAsync(x => x.ControlSetTemplateId, ct).ConfigureAwait(false);

    private static PropertyLocationKind? KindOf(ControlAppliesTo appliesTo) => appliesTo switch
    {
        ControlAppliesTo.EachStable => PropertyLocationKind.Stable,
        ControlAppliesTo.EachRoom => PropertyLocationKind.Room,
        ControlAppliesTo.EachOutdoor => PropertyLocationKind.Outdoor,
        _ => null
    };

    /// <summary>A template's names in every active language (Danish where it has none) and its live fields.</summary>
    private sealed record TemplateFacts(IReadOnlyList<(int LanguageId, string Name)> Names, int DanishLanguageId,
        IReadOnlyList<ControlRhythmField> Fields);

    private async Task<Dictionary<int, TemplateFacts>> TemplateFactsAsync(
        IReadOnlyList<(int TemplateId, int CheckListId)> templates, CancellationToken ct)
    {
        var templateIds = templates.Select(x => x.TemplateId).ToList();
        // A field retired by a later version of a locked template sets no rhythm.
        var retired = (await dbContext.ControlTemplateFields.AsNoTracking()
                .Where(x => templateIds.Contains(x.ControlTemplateId) && x.WorkflowState != Removed &&
                            x.RetiredInVersion != null)
                .Select(x => x.FieldId)
                .ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var languages = await sdk.Languages.AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.LanguageCode })
            .ToListAsync(ct).ConfigureAwait(false);
        var danishId = languages.FirstOrDefault(x => x.LanguageCode == "da")?.Id
                       ?? await sdk.Languages.AsNoTracking().Where(x => x.LanguageCode == "da").Select(x => x.Id)
                           .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var languageIds = languages.Select(x => x.Id).Append(danishId).Distinct().ToList();

        var formIds = templates.Select(x => x.CheckListId).Distinct().ToList();
        var texts = (await sdk.CheckListTranslations.AsNoTracking()
                .Where(x => formIds.Contains(x.CheckListId) && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .Select(x => new { x.CheckListId, x.LanguageId, x.Text })
                .ToListAsync(ct).ConfigureAwait(false))
            .Where(x => !string.IsNullOrWhiteSpace(x.Text))
            .GroupBy(x => (x.CheckListId, x.LanguageId))
            .ToDictionary(g => g.Key, g => g.First().Text!);

        var pages = await sdk.CheckLists.AsNoTracking()
            .Where(x => x.ParentId != null && formIds.Contains(x.ParentId.Value) && x.WorkflowState != Removed)
            .Select(x => new { x.Id, ParentId = x.ParentId!.Value })
            .ToListAsync(ct).ConfigureAwait(false);
        var pageIds = pages.Select(x => x.Id).ToList();
        var fields = await sdk.Fields.AsNoTracking()
            .Where(x => x.CheckListId != null && pageIds.Contains(x.CheckListId.Value) && x.ParentFieldId == null &&
                        x.WorkflowState != Removed)
            .Select(x => new { x.Id, PageId = x.CheckListId!.Value, x.DisplayIndex, x.FrequencyUnit, x.FrequencyEvery })
            .ToListAsync(ct).ConfigureAwait(false);
        var fieldsByForm = fields
            .Where(x => !retired.Contains(x.Id))
            .Join(pages, f => f.PageId, p => p.Id, (f, p) => new { p.ParentId, Field = f })
            .GroupBy(x => x.ParentId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Field).OrderBy(x => x.DisplayIndex).ThenBy(x => x.Id)
                .Select(x => new ControlRhythmField(x.Id, x.FrequencyUnit, x.FrequencyEvery)).ToList());

        return templates.ToDictionary(t => t.TemplateId, t =>
        {
            var danish = texts.GetValueOrDefault((t.CheckListId, danishId)) ?? string.Empty;
            var names = languageIds
                .Select(languageId => (languageId, texts.GetValueOrDefault((t.CheckListId, languageId)) ?? danish))
                .ToList();
            return new TemplateFacts(names, danishId,
                fieldsByForm.GetValueOrDefault(t.CheckListId) ?? []);
        });
    }
}
