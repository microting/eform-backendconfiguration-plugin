#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceReports;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.eFormApi.BasePn.Abstractions;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceStatus;

/// <summary>One control of a set: its key's links (all generations, own points) and its current Main link.</summary>
internal sealed record ControlKey(int SetId, ControlTaskLink Main, List<ControlTaskLink> Links);

/// <summary>Name (the task's Danish name, else the written one) and state of each control.</summary>
internal sealed record ControlFacts(
    Dictionary<int, string> Names, Dictionary<int, ControlEffectiveState> States, int DanishLanguageId);

/// <summary>The control folders: top-level folder of a template, folder names, and "this folder or below it".</summary>
internal sealed class ControlFolderLookup(
    IReadOnlyDictionary<int, int?> folderOfTemplate, IReadOnlyDictionary<int, (int? ParentId, string? Name)> folders)
{
    /// <summary>Folders deeper than this are not walked further (a cycle in the data cannot hang a read).</summary>
    private const int FolderDepthLimit = 32;

    /// <summary>The template's top-level folder, 0 when it has none (or its folder is removed).</summary>
    internal int Top(int templateId)
    {
        if (folderOfTemplate.GetValueOrDefault(templateId) is not { } folderId || !folders.ContainsKey(folderId))
        {
            return 0;
        }

        for (var depth = 0; depth < FolderDepthLimit && folders[folderId].ParentId is { } parent
                            && folders.ContainsKey(parent); depth++)
        {
            folderId = parent;
        }

        return folderId;
    }

    internal string Name(int folderId) => folders[folderId].Name ?? "";

    /// <summary>Whether the template's folder is <paramref name="folderId"/> or lies below it.</summary>
    internal bool IsAtOrBelow(int templateId, int folderId)
    {
        if (folderOfTemplate.GetValueOrDefault(templateId) is not { } current || !folders.ContainsKey(current))
        {
            return false;
        }

        for (var depth = 0; depth <= FolderDepthLimit; depth++)
        {
            if (current == folderId)
            {
                return true;
            }

            if (folders[current].ParentId is not { } parent || !folders.ContainsKey(parent))
            {
                return false;
            }

            current = parent;
        }

        return false;
    }
}

/// <inheritdoc />
internal sealed class ControlScopeReader(BackendConfigurationPnDbContext dbContext, IEFormCoreService coreHelper)
    : IControlScopeReader
{
    private const string Removed = Constants.WorkflowStates.Removed;

    public async Task<IReadOnlyList<ControlKey>> KeysAsync(IReadOnlyCollection<int> setIds,
        IReadOnlyCollection<int>? propertyIds, CancellationToken ct)
    {
        var rollouts = await LiveRollouts(setIds).ToListAsync(ct).ConfigureAwait(false);
        var setOfRollout = rollouts.ToDictionary(x => x.Id, x => x.ControlSetId);
        var rolloutIds = rollouts.Select(x => x.Id).ToList();
        // The live properties: links on a removed property are left out.
        var liveProperties = (await dbContext.Properties.AsNoTracking()
                .Where(x => x.WorkflowState != Removed && (propertyIds == null || propertyIds.Contains(x.Id)))
                .Select(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();

        var links = (await dbContext.ControlTaskLinks.AsNoTracking()
                .Where(x => rolloutIds.Contains(x.ControlRolloutId) && x.WorkflowState != Removed
                                                                    && (propertyIds == null
                                                                        || propertyIds.Contains(x.PropertyId)))
                .ToListAsync(ct).ConfigureAwait(false))
            .Where(x => liveProperties.Contains(x.PropertyId))
            .ToList();
        return links
            .GroupBy(x => (SetId: setOfRollout[x.ControlRolloutId], x.PropertyId, x.ControlTemplateId, x.LocationKey))
            .Select(g => CurrentMain(g) is { } main ? new ControlKey(g.Key.SetId, main, g.ToList()) : null)
            .OfType<ControlKey>()
            .ToList();
    }

    public async Task<ControlFacts> FactsAsync(IReadOnlyList<ControlTaskLink> mains, MicrotingDbContext sdk,
        CancellationToken ct)
    {
        var taskIds = mains.Select(x => x.AreaRulePlanningId).Where(x => x != 0).Distinct().ToList();
        var tasks = taskIds.Count == 0
            ? []
            : await dbContext.AreaRulePlannings.AsNoTracking()
                .Where(x => taskIds.Contains(x.Id) && x.WorkflowState != Removed)
                .Select(x => new { x.Id, x.Status, x.AreaRuleId })
                .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        var danishId = await ControlNaming.DanishLanguageIdAsync(sdk, ct).ConfigureAwait(false);
        var ruleIds = tasks.Values.Select(x => x.AreaRuleId).Distinct().ToList();
        var names = ruleIds.Count == 0
            ? []
            : (await dbContext.AreaRuleTranslations.AsNoTracking()
                    .Where(x => ruleIds.Contains(x.AreaRuleId) && x.LanguageId == danishId && x.WorkflowState != Removed)
                    .Select(x => new { x.AreaRuleId, x.Name })
                    .ToListAsync(ct).ConfigureAwait(false))
                .GroupBy(x => x.AreaRuleId)
                .ToDictionary(g => g.Key, g => g.First().Name);
        var nameOf = new Dictionary<int, string>();
        var stateOf = new Dictionary<int, ControlEffectiveState>();
        foreach (var link in mains)
        {
            var task = tasks.GetValueOrDefault(link.AreaRulePlanningId);
            nameOf[link.Id] = ControlNaming.Pick(task == null ? null : names.GetValueOrDefault(task.AreaRuleId),
                link.WrittenName);
            stateOf[link.Id] = ControlEffectiveStateReader.Read(link.State, task?.Status, link.AreaRulePlanningId != 0);
        }

        return new ControlFacts(nameOf, stateOf, danishId);
    }

    public async Task<HashSet<int>> OpenTaskIdsAsync(IReadOnlyCollection<int> taskIds, CancellationToken ct) =>
        taskIds.Count == 0
            ? []
            : (await OpenAdhocTasks().Where(x => taskIds.Contains(x.Id)).Select(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false)).ToHashSet();

    /// <summary>Every link id of the keys, mapped to its key's control (Main link) id.</summary>
    internal static Dictionary<int, int> ControlOfLink(IEnumerable<ControlKey> keys) =>
        keys.SelectMany(k => k.Links.Select(l => (LinkId: l.Id, ControlLinkId: k.Main.Id)))
            .ToDictionary(x => x.LinkId, x => x.ControlLinkId);

    /// <summary>
    /// Open follow-ups per control, now (not per period), in one query: hits with an Adhoc task that is still open.
    /// A follow-up M6 made has no hit and is never counted.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, int>> OpenFollowUpsAsync(IReadOnlyDictionary<int, int> controlOfLink,
        CancellationToken ct)
    {
        if (controlOfLink.Count == 0)
        {
            return new Dictionary<int, int>();
        }

        var linkIds = controlOfLink.Keys.ToList();
        var open = await (from hit in dbContext.ControlRuleHits.AsNoTracking()
                          join task in OpenAdhocTasks() on hit.AdhocTaskId equals task.Id
                          where linkIds.Contains(hit.ControlTaskLinkId) && hit.WorkflowState != Removed
                                && hit.LogbookEntryId == null
                          select new { hit.ControlTaskLinkId, TaskId = task.Id })
            .ToListAsync(ct).ConfigureAwait(false);
        return open.GroupBy(x => controlOfLink[x.ControlTaskLinkId])
            .ToDictionary(g => g.Key, g => g.Select(x => x.TaskId).Distinct().Count());
    }

    /// <summary>An Adhoc task that is live and neither Done nor Archived, by its status and by its flags.</summary>
    public IQueryable<AdhocTaskEntity> OpenAdhocTasks() =>
        dbContext.AdhocTasks.AsNoTracking().Where(x => x.WorkflowState != Removed
                                                      && x.Status != AdhocTaskStatus.Done
                                                      && x.Status != AdhocTaskStatus.Archived
                                                      && !x.Completed && !x.Archived);

    /// <summary>Field types that are not checks (info text, a PDF to read, the signature): never a sub-control.</summary>
    private static readonly string[] NotChecks =
        [Constants.FieldTypes.None, Constants.FieldTypes.ShowPdf, Constants.FieldTypes.Signature];

    /// <summary>The control's checks (the template form's top-level fields, minus retired ones and the
    /// <see cref="NotChecks"/> types), labels in the language.</summary>
    public async Task<List<ControlSubControlModel>> SubControlsAsync(MicrotingDbContext sdk, int templateId,
        int languageId, CancellationToken ct)
    {
        var checkListId = await dbContext.ControlTemplates.AsNoTracking().Where(x => x.Id == templateId)
            .Select(x => x.CheckListId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var retired = (await dbContext.ControlTemplateFields.AsNoTracking()
                .Where(x => x.ControlTemplateId == templateId && x.WorkflowState != Removed && x.RetiredInVersion != null)
                .Select(x => x.FieldId)
                .ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();
        var fields = await (from field in sdk.Fields.AsNoTracking()
                            join page in sdk.CheckLists.AsNoTracking() on field.CheckListId equals page.Id
                            where page.ParentId == checkListId && page.WorkflowState != Removed
                                  && field.WorkflowState != Removed && field.ParentFieldId == null
                                  && (field.FieldType == null || !NotChecks.Contains(field.FieldType.Type))
                            orderby page.DisplayIndex, field.DisplayIndex, field.Id
                            select field.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        fields = fields.Where(x => !retired.Contains(x)).ToList();
        var labels = await FieldLabelsAsync(sdk, fields, languageId, ct).ConfigureAwait(false);
        return fields.Select(x => new ControlSubControlModel { FieldId = x, Label = labels.GetValueOrDefault(x, "") })
            .ToList();
    }

    public async Task<Dictionary<int, string>> FieldLabelsAsync(MicrotingDbContext sdk,
        IReadOnlyCollection<int> fieldIds, int languageId, CancellationToken ct) =>
        fieldIds.Count == 0
            ? []
            : (await sdk.FieldTranslations.AsNoTracking()
                    .Where(x => fieldIds.Contains(x.FieldId) && x.LanguageId == languageId && x.WorkflowState != Removed)
                    .OrderBy(x => x.Id)
                    .Select(x => new { x.FieldId, x.Text })
                    .ToListAsync(ct).ConfigureAwait(false))
                .GroupBy(x => x.FieldId)
                .ToDictionary(g => g.Key, g => g.First().Text ?? "");

    public async Task<ControlFolderLookup> FoldersAsync(IReadOnlyCollection<int> templateIds, CancellationToken ct)
    {
        var folderOfTemplate = await dbContext.ControlTemplates.AsNoTracking()
            .Where(x => templateIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.ControlFolderId, ct).ConfigureAwait(false);
        var folders = await dbContext.ControlFolders.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.ParentId, x.Name })
            .ToDictionaryAsync(x => x.Id, x => (x.ParentId, x.Name), ct).ConfigureAwait(false);
        return new ControlFolderLookup(
            folderOfTemplate.ToDictionary(x => x.Key, x => x.Value), folders);
    }

    public async Task<IReadOnlyList<int>> LivePropertiesAsync(int setId, CancellationToken ct)
    {
        var rolloutIds = await LiveRollouts([setId]).Select(x => x.Id).ToListAsync(ct).ConfigureAwait(false);
        if (rolloutIds.Count == 0)
        {
            return [];
        }

        var propertyIds = await dbContext.ControlRolloutProperties.AsNoTracking()
            .Where(x => rolloutIds.Contains(x.ControlRolloutId) && x.WorkflowState != Removed)
            .Select(x => x.PropertyId).Distinct().ToListAsync(ct).ConfigureAwait(false);
        return (await dbContext.Properties.AsNoTracking()
                .Where(x => propertyIds.Contains(x.Id) && x.WorkflowState != Removed)
                .Select(x => new { x.Id, x.Name })
                .ToListAsync(ct).ConfigureAwait(false))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id)
            .Select(x => x.Id)
            .ToList();
    }

    public async Task<IReadOnlyList<ReportControl>> ReportControlsAsync(ControlReportScope scope, int propertyId,
        CancellationToken ct)
    {
        var keys = await KeysAsync([scope.SetId], [propertyId], ct).ConfigureAwait(false);
        keys = keys.Where(x => !scope.ExcludedTemplateIds.Contains(x.Main.ControlTemplateId)).ToList();
        if (keys.Count == 0)
        {
            return [];
        }

        var templateIds = keys.Select(x => x.Main.ControlTemplateId).Distinct().ToList();
        var folders = await FoldersAsync(templateIds, ct).ConfigureAwait(false);
        if (scope.ControlFolderId is { } folderId)
        {
            keys = keys.Where(x => folders.IsAtOrBelow(x.Main.ControlTemplateId, folderId)).ToList();
        }

        var checkLists = await dbContext.ControlTemplates.AsNoTracking()
            .Where(x => templateIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.CheckListId, ct).ConfigureAwait(false);
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var facts = await FactsAsync(keys.Select(x => x.Main).ToList(), sdk, ct).ConfigureAwait(false);
        var placeIds = keys.Select(x => x.Main.LocationKey).Where(x => x != 0).Distinct().ToList();
        var placeNames = placeIds.Count == 0
            ? []
            : await dbContext.PropertyLocations.AsNoTracking().Where(x => placeIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);

        return keys.Select(x =>
            {
                var top = folders.Top(x.Main.ControlTemplateId);
                return new ReportControl(x.Main.Id, x.Main.PropertyId, x.Main.ControlTemplateId,
                    checkLists.GetValueOrDefault(x.Main.ControlTemplateId), top,
                    top == 0 ? ControlStatusAggregator.NoFolderName : folders.Name(top), x.Main.LocationKey,
                    x.Main.LocationKey == 0 ? null : placeNames.GetValueOrDefault(x.Main.LocationKey, ""),
                    facts.Names[x.Main.Id], facts.States[x.Main.Id], PlanningIdsOf(x.Links),
                    x.Links.Select(l => l.Id).ToList());
            })
            .OrderBy(x => x.FolderId == 0)
            .ThenBy(x => x.GroupName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.FolderId)
            .ThenBy(x => x.LocationKey != 0)
            .ThenBy(x => x.AreaName ?? "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.LocationKey)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.LinkId)
            .ToList();
    }

    private IQueryable<ControlRollout> LiveRollouts(IReadOnlyCollection<int> setIds) =>
        dbContext.ControlRollouts.AsNoTracking()
            .Where(x => setIds.Contains(x.ControlSetId) && x.WorkflowState != Removed);

    /// <summary>The key's control: its highest-generation Main link (null when the key has none).</summary>
    internal static ControlTaskLink? CurrentMain(IEnumerable<ControlTaskLink> keyLinks) =>
        keyLinks.Where(x => x.Part == ControlTaskPart.Main)
            .OrderByDescending(x => x.Generation).ThenByDescending(x => x.Id)
            .FirstOrDefault();

    /// <summary>Every planning of the key: all generations, Main and own points.</summary>
    internal static IReadOnlyCollection<int> PlanningIdsOf(IEnumerable<ControlTaskLink> keyLinks) =>
        keyLinks.Select(x => x.ItemPlanningId).Where(x => x > 0).Distinct().ToList();

    /// <summary>A retracted round (Compliance row removed, never done) is not a round; a done one stays.</summary>
    internal static List<ControlRound> Counted(IEnumerable<ControlRound> rounds) =>
        rounds.Where(x => x.Done || !x.ComplianceRemoved).ToList();
}
