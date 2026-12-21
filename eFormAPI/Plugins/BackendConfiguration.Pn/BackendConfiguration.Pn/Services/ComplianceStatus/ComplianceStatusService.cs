#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using ReportService =
    BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService.BackendConfigurationComplianceReportService;

namespace BackendConfiguration.Pn.Services.ComplianceStatus;

/// <inheritdoc />
/// <remarks>
/// A set's controls: the live links of its live rollouts, one control per (property, template, place); the control
/// is the key's highest-generation Main link, and its rounds are those of every planning of the key (all generations,
/// own points included), read by the report service's <see cref="ReportService.ReadControlRoundsAsync"/>.
/// Overview is not called.
/// </remarks>
internal sealed class ComplianceStatusService(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper,
    ReportService reports) : IComplianceStatusService
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>A period may not start before this day.</summary>
    internal static readonly DateTime EarliestFrom = new(2000, 1, 1);

    /// <summary>Folders deeper than this are not walked further (a cycle in the data cannot hang a read).</summary>
    private const int FolderDepthLimit = 32;

    /// <summary>Clock seam, as the report service's: a test pins "today".</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>The service as the plugin and the test fixtures register it: with the concrete report service.</summary>
    internal static ComplianceStatusService Create(IServiceProvider services) =>
        ActivatorUtilities.CreateInstance<ComplianceStatusService>(services,
            (ReportService)services
                .GetRequiredService<IBackendConfigurationComplianceReportService>());

    /// <summary>
    /// Whether the office may register the round at all: the control is not closed or deleted outside, the round has
    /// a deployed case and its Compliance row is live, and its deadline is not after today. "Udfør fra kontoret"
    /// refuses the same rounds, so the red chip never offers a registration the server would then refuse.
    /// </summary>
    internal static bool MayRegister(ControlEffectiveState state, bool caseDeployed, bool complianceLive,
        DateTime deadline, DateTime today) =>
        state is not (ControlEffectiveState.Closed or ControlEffectiveState.DeletedOutside)
        && caseDeployed && complianceLive && deadline.Date <= today.Date;

    // ------------------------------------------------------------------ the three reads

    public async Task<OperationDataResult<List<ControlStatusSetRowModel>>> ListAsync(DateTime from, DateTime to,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        RequireValidPeriod(from, to);
        var sets = await dbContext.ControlSets.AsNoTracking()
            .Where(x => x.WorkflowState != Removed)
            .Select(x => new StatusSet(x.Id, x.Name, x.IsLocked))
            .ToListAsync(ct).ConfigureAwait(false);
        if (sets.Count == 0)
        {
            return new OperationDataResult<List<ControlStatusSetRowModel>>(true, []);
        }

        var (input, propertyCounts) = await LoadAsync(sets, from, to, ct).ConfigureAwait(false);
        var rows = ControlStatusAggregator.Totals(input).Select(x => new ControlStatusSetRowModel
        {
            SetId = x.SetId, Name = x.Name, IsLocked = x.IsLocked,
            PropertyCount = propertyCounts.GetValueOrDefault(x.SetId), Numbers = x.Numbers
        }).ToList();
        return new OperationDataResult<List<ControlStatusSetRowModel>>(true, rows);
    }

    public async Task<OperationDataResult<ControlStatusSetModel>> GetSetAsync(int setId, DateTime from, DateTime to,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        RequireValidPeriod(from, to);
        var set = await dbContext.ControlSets.AsNoTracking()
                      .Where(x => x.Id == setId && x.WorkflowState != Removed)
                      .Select(x => new StatusSet(x.Id, x.Name, x.IsLocked))
                      .FirstOrDefaultAsync(ct).ConfigureAwait(false)
                  ?? throw ComplianceRequestException.NotFound(ComplianceStatusErrors.SetNotFound);

        var (input, propertyCounts) = await LoadAsync([set], from, to, ct).ConfigureAwait(false);
        var tree = ControlStatusAggregator.Tree(input).Single();
        return new OperationDataResult<ControlStatusSetModel>(true, new ControlStatusSetModel
        {
            SetId = tree.SetId, Name = tree.Name, IsLocked = tree.IsLocked,
            PropertyCount = propertyCounts.GetValueOrDefault(tree.SetId), Numbers = tree.Numbers,
            Properties = tree.Properties
        });
    }

    public async Task<OperationDataResult<ControlRoundsModel>> GetRoundsAsync(int linkId, DateTime from, DateTime to,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        RequireValidPeriod(from, to);
        var today = Today();
        var asked = await dbContext.ControlTaskLinks.AsNoTracking()
                        .Where(x => x.Id == linkId && x.WorkflowState != Removed)
                        .Join(dbContext.ControlRollouts.Where(r => r.WorkflowState != Removed),
                            l => l.ControlRolloutId, r => r.Id, (l, r) => new { Link = l, r.ControlSetId })
                        .FirstOrDefaultAsync(ct).ConfigureAwait(false)
                    ?? throw ComplianceRequestException.NotFound(ComplianceStatusErrors.ControlNotFound);
        // A control on a removed property is not in the set's tree either.
        var propertyName = await dbContext.Properties.AsNoTracking()
                               .Where(x => x.Id == asked.Link.PropertyId && x.WorkflowState != Removed)
                               .Select(x => x.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false)
                           ?? throw ComplianceRequestException.NotFound(ComplianceStatusErrors.ControlNotFound);

        var keyLinks = await (from link in dbContext.ControlTaskLinks.AsNoTracking()
                              join rollout in LiveRollouts([asked.ControlSetId]) on link.ControlRolloutId equals rollout.Id
                              where link.WorkflowState != Removed
                                    && link.PropertyId == asked.Link.PropertyId
                                    && link.ControlTemplateId == asked.Link.ControlTemplateId
                                    && link.LocationKey == asked.Link.LocationKey
                              select link)
            .ToListAsync(ct).ConfigureAwait(false);
        var control = CurrentMain(keyLinks)
                      ?? throw ComplianceRequestException.NotFound(ComplianceStatusErrors.ControlNotFound);
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var facts = await ControlFactsAsync([control], sdk, ct).ConfigureAwait(false);
        var state = facts.States[control.Id];

        var rounds = Counted(await reports.ReadControlRoundsAsync(PlanningIdsOf(keyLinks), [control.PropertyId],
                from, to, today, ct).ConfigureAwait(false))
            .OrderByDescending(x => x.Deadline).ThenByDescending(x => x.ComplianceId)
            .ToList();
        var caseIds = rounds.Select(x => x.MicrotingSdkCaseId).Where(x => x > 0).Distinct().ToList();
        var registrars = caseIds.Count == 0
            ? []
            : (await dbContext.ControlOfficeRegistrations.AsNoTracking()
                    .Where(x => caseIds.Contains(x.MicrotingSdkCaseId) && x.WorkflowState != Removed)
                    .Select(x => new { x.MicrotingSdkCaseId, x.RegisteredByName })
                    .ToListAsync(ct).ConfigureAwait(false))
                .GroupBy(x => x.MicrotingSdkCaseId)
                .ToDictionary(g => g.Key, g => g.First().RegisteredByName);
        var hits = caseIds.Count == 0
            ? []
            : await dbContext.ControlRuleHits.AsNoTracking()
                .Where(x => caseIds.Contains(x.MicrotingSdkCaseId) && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false);
        var hitTaskIds = hits.Where(x => x.AdhocTaskId != null).Select(x => x.AdhocTaskId!.Value).Distinct().ToList();
        var openTaskIds = hitTaskIds.Count == 0
            ? []
            : (await OpenAdhocTasks().Where(x => hitTaskIds.Contains(x.Id)).Select(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false)).ToHashSet();

        var siteIds = rounds.Where(x => x.WorkerSiteId != null).Select(x => x.WorkerSiteId!.Value).Distinct().ToList();
        var siteNames = siteIds.Count == 0
            ? []
            : await sdk.Sites.AsNoTracking().Where(x => siteIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        var subControls = await SubControlsAsync(sdk, control.ControlTemplateId, facts.DanishLanguageId, ct)
            .ConfigureAwait(false);
        var labels = subControls.ToDictionary(x => x.FieldId, x => x.Label);
        var otherFieldIds = hits.Select(x => x.FieldId).Where(x => !labels.ContainsKey(x)).Distinct().ToList();
        foreach (var (fieldId, text) in await FieldLabelsAsync(sdk, otherFieldIds, facts.DanishLanguageId, ct)
                     .ConfigureAwait(false))
        {
            labels[fieldId] = text;
        }

        var hitsByCase = hits.ToLookup(x => x.MicrotingSdkCaseId);
        var model = new ControlRoundsModel
        {
            LinkId = control.Id,
            ControlName = facts.Names[control.Id],
            PropertyName = propertyName,
            SubControls = subControls,
            Rounds = rounds.Select(round =>
            {
                var due = ControlStatusAggregator.IsDue(round, today);
                var registrar = registrars.GetValueOrDefault(round.MicrotingSdkCaseId);
                var roundHits = hitsByCase[round.MicrotingSdkCaseId];
                return new ControlRoundModel
                {
                    ComplianceId = round.ComplianceId,
                    Date = round.Deadline.Date,
                    Due = due,
                    Done = round.Done,
                    DoneDate = round.DoneDate,
                    WorkerInitials = round.Done && round.WorkerSiteId is { } site
                        ? Initials(siteNames.GetValueOrDefault(site))
                        : null,
                    RegisteredByOffice = registrar != null,
                    RegisteredByName = registrar,
                    // A deviation is a follow-up hit (the office's, or a rule's); the other rule hits are not.
                    Deviations = roundHits.Where(hit => hit.Action == FieldRuleAction.CreateFollowUp)
                        .Select(hit => new ControlRoundDeviationModel
                        {
                            FieldId = hit.FieldId,
                            FieldLabel = labels.GetValueOrDefault(hit.FieldId, ""),
                            Text = hit.Text,
                            AdhocTaskId = hit.AdhocTaskId,
                            Open = hit.AdhocTaskId is { } task && openTaskIds.Contains(task)
                        }).ToList(),
                    // "påmindelse <dato>": the earliest reminder day of the round's reminder rules.
                    RemindOn = roundHits.Where(hit => hit.Action == FieldRuleAction.SendReminder)
                        .Min(hit => hit.RemindOn),
                    // Only a registered round: the retry is the registration's repeat (RegisteredByName is never null).
                    // A round the app completed too (part 4b) owes none of the office's own deviation follow-ups (the
                    // repeat makes none); an office rule's follow-up it still owes.
                    FollowUpsPending = registrar != null && roundHits.Any(hit => ControlFollowUpRules.IsOwed(hit)
                        && (hit.FieldRuleId > 0 || !roundHits.Any(ControlFollowUpRules.IsAppRuled))),
                    CanRegister = due && !round.Done && MayRegister(state, round.MicrotingSdkCaseId > 0,
                        !round.ComplianceRemoved, round.Deadline, today)
                };
            }).ToList()
        };
        return new OperationDataResult<ControlRoundsModel>(true, model);
    }

    // ------------------------------------------------------------------ the set's controls and numbers

    /// <summary>Everything the aggregator needs for the sets, and the number of live rollout properties per set.</summary>
    private async Task<(StatusInput Input, Dictionary<int, int> PropertyCounts)> LoadAsync(
        IReadOnlyList<StatusSet> sets, DateTime from, DateTime to, CancellationToken ct)
    {
        var today = Today();
        var setIds = sets.Select(x => x.SetId).ToList();
        var rollouts = await LiveRollouts(setIds).ToListAsync(ct).ConfigureAwait(false);
        var setOfRollout = rollouts.ToDictionary(x => x.Id, x => x.ControlSetId);
        var rolloutIds = rollouts.Select(x => x.Id).ToList();
        // The live properties, read once: rollout properties and links on a removed property are left out.
        var properties = await dbContext.Properties.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .ToDictionaryAsync(x => x.Id, x => new StatusProperty(x.Id, x.Name, x.CHR), ct).ConfigureAwait(false);

        var rolloutProperties = (await dbContext.ControlRolloutProperties.AsNoTracking()
                .Where(x => rolloutIds.Contains(x.ControlRolloutId) && x.WorkflowState != Removed)
                .Select(x => new { x.ControlRolloutId, x.PropertyId })
                .ToListAsync(ct).ConfigureAwait(false))
            .Where(x => properties.ContainsKey(x.PropertyId))
            .Select(x => (SetId: setOfRollout[x.ControlRolloutId], x.PropertyId))
            .Distinct()
            .ToList();
        var propertyCounts = rolloutProperties.GroupBy(x => x.SetId).ToDictionary(g => g.Key, g => g.Count());

        var links = (await dbContext.ControlTaskLinks.AsNoTracking()
                .Where(x => rolloutIds.Contains(x.ControlRolloutId) && x.WorkflowState != Removed)
                .ToListAsync(ct).ConfigureAwait(false))
            .Where(x => properties.ContainsKey(x.PropertyId))
            .ToList();
        var keys = links
            .GroupBy(x => (SetId: setOfRollout[x.ControlRolloutId], x.PropertyId, x.ControlTemplateId, x.LocationKey))
            .Select(g => CurrentMain(g) is { } main ? new ControlKey(g.Key.SetId, main, g.ToList()) : null)
            .OfType<ControlKey>()
            .ToList();

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var facts = await ControlFactsAsync(keys.Select(x => x.Main).ToList(), sdk, ct).ConfigureAwait(false);
        var templateIds = keys.Select(x => x.Main.ControlTemplateId).ToList();
        var setTemplates = await (from row in dbContext.ControlSetTemplates.AsNoTracking()
                                  join template in dbContext.ControlTemplates.AsNoTracking()
                                      on row.ControlTemplateId equals template.Id
                                  where setIds.Contains(row.ControlSetId) && row.WorkflowState != Removed
                                        && template.WorkflowState != Removed
                                        && row.AppliesTo != ControlAppliesTo.Property
                                  select new { row.ControlSetId, row.ControlTemplateId, row.AppliesTo })
            .ToListAsync(ct).ConfigureAwait(false);
        var allTemplateIds = templateIds.Concat(setTemplates.Select(x => x.ControlTemplateId)).Distinct().ToList();
        var folderOfTemplate = await dbContext.ControlTemplates.AsNoTracking()
            .Where(x => allTemplateIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.ControlFolderId, ct).ConfigureAwait(false);
        var folders = await dbContext.ControlFolders.AsNoTracking().Where(x => x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.ParentId, x.Name })
            .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);

        int TopFolder(int templateId)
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

        var controls = keys.Select(x => new StatusControl(x.Main.Id, x.SetId, x.Main.PropertyId,
                TopFolder(x.Main.ControlTemplateId), x.Main.LocationKey, facts.Names[x.Main.Id],
                facts.States[x.Main.Id], PlanningIdsOf(x.Links)))
            .ToList();

        // An "each stable / room / outdoor" template on a rollout property without a live Compliance place of the kind.
        var propertyIds = rolloutProperties.Select(x => x.PropertyId).Concat(controls.Select(x => x.PropertyId))
            .Distinct().ToList();
        var placeKinds = setTemplates.Count == 0
            ? []
            : (await dbContext.PropertyLocations.AsNoTracking()
                    .Where(x => propertyIds.Contains(x.PropertyId) && x.WorkflowState != Removed
                                && x.Modules.Any(m => m.Module == LocationModule.Compliance && m.WorkflowState != Removed))
                    .Select(x => new { x.PropertyId, x.Kind })
                    .ToListAsync(ct).ConfigureAwait(false))
                .Select(x => (x.PropertyId, x.Kind))
                .ToHashSet();
        var missing = (from template in setTemplates
                       join property in rolloutProperties on template.ControlSetId equals property.SetId
                       let kind = KindOf(template.AppliesTo)
                       where kind != null && !placeKinds.Contains((property.PropertyId, kind.Value))
                       select new MissingArea(template.ControlSetId, property.PropertyId,
                           TopFolder(template.ControlTemplateId), kind.Value))
            .Distinct()
            .ToList();

        var placeIds = controls.Select(x => x.LocationKey).Where(x => x != 0).Distinct().ToList();
        var placeNames = placeIds.Count == 0
            ? []
            : await dbContext.PropertyLocations.AsNoTracking().Where(x => placeIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        var folderNames = controls.Select(x => x.FolderId).Concat(missing.Select(x => x.FolderId))
            .Where(x => x != 0).Distinct()
            .ToDictionary(x => x, x => folders[x].Name ?? "");

        var openFollowUps = await OpenFollowUpsAsync(keys, ct).ConfigureAwait(false);
        var rounds = Counted(await reports.ReadControlRoundsAsync(controls.SelectMany(x => x.PlanningIds).ToHashSet(),
            controls.Select(x => x.PropertyId).Distinct().ToList(), from, to, today, ct).ConfigureAwait(false));

        var shownProperties = propertyIds.ToDictionary(x => x, x => properties[x]);
        return (new StatusInput(sets, controls, rounds, openFollowUps, missing, shownProperties, folderNames, placeNames,
            today), propertyCounts);
    }

    /// <summary>
    /// Open follow-ups per control, now (not per period), in one query: hits with an Adhoc task that is still open.
    /// A follow-up M6 made has no hit and is never counted.
    /// </summary>
    private async Task<IReadOnlyDictionary<int, int>> OpenFollowUpsAsync(IReadOnlyList<ControlKey> keys,
        CancellationToken ct)
    {
        var controlOf = keys.SelectMany(k => k.Links.Select(l => (LinkId: l.Id, ControlLinkId: k.Main.Id)))
            .ToDictionary(x => x.LinkId, x => x.ControlLinkId);
        if (controlOf.Count == 0)
        {
            return new Dictionary<int, int>();
        }

        var linkIds = controlOf.Keys.ToList();
        var open = await (from hit in dbContext.ControlRuleHits.AsNoTracking()
                          join task in OpenAdhocTasks() on hit.AdhocTaskId equals task.Id
                          where linkIds.Contains(hit.ControlTaskLinkId) && hit.WorkflowState != Removed
                          select new { hit.ControlTaskLinkId, TaskId = task.Id })
            .ToListAsync(ct).ConfigureAwait(false);
        return open.GroupBy(x => controlOf[x.ControlTaskLinkId])
            .ToDictionary(g => g.Key, g => g.Select(x => x.TaskId).Distinct().Count());
    }

    /// <summary>An Adhoc task that is live and neither Done nor Archived, by its status and by its flags.</summary>
    private IQueryable<AdhocTaskEntity> OpenAdhocTasks() =>
        dbContext.AdhocTasks.AsNoTracking().Where(x => x.WorkflowState != Removed
                                                      && x.Status != AdhocTaskStatus.Done
                                                      && x.Status != AdhocTaskStatus.Archived
                                                      && !x.Completed && !x.Archived);

    /// <summary>One control of a set: its key's links (all generations, own points) and its current Main link.</summary>
    private sealed record ControlKey(int SetId, ControlTaskLink Main, List<ControlTaskLink> Links);

    /// <summary>Name (the task's Danish name, else the written one) and state of each control.</summary>
    private sealed record ControlFacts(
        Dictionary<int, string> Names, Dictionary<int, ControlEffectiveState> States, int DanishLanguageId);

    private async Task<ControlFacts> ControlFactsAsync(IReadOnlyList<ControlTaskLink> mains,
        Microting.eForm.Infrastructure.MicrotingDbContext sdk, CancellationToken ct)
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

    /// <summary>The control's fields (the template form's top-level fields, minus retired ones), Danish labels.</summary>
    private async Task<List<ControlSubControlModel>> SubControlsAsync(Microting.eForm.Infrastructure.MicrotingDbContext sdk,
        int templateId, int danishId, CancellationToken ct)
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
                            orderby page.DisplayIndex, field.DisplayIndex, field.Id
                            select field.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        fields = fields.Where(x => !retired.Contains(x)).ToList();
        var labels = await FieldLabelsAsync(sdk, fields, danishId, ct).ConfigureAwait(false);
        return fields.Select(x => new ControlSubControlModel { FieldId = x, Label = labels.GetValueOrDefault(x, "") })
            .ToList();
    }

    private static async Task<Dictionary<int, string>> FieldLabelsAsync(
        Microting.eForm.Infrastructure.MicrotingDbContext sdk, IReadOnlyCollection<int> fieldIds, int danishId,
        CancellationToken ct) =>
        fieldIds.Count == 0
            ? []
            : (await sdk.FieldTranslations.AsNoTracking()
                    .Where(x => fieldIds.Contains(x.FieldId) && x.LanguageId == danishId && x.WorkflowState != Removed)
                    .OrderBy(x => x.Id)
                    .Select(x => new { x.FieldId, x.Text })
                    .ToListAsync(ct).ConfigureAwait(false))
                .GroupBy(x => x.FieldId)
                .ToDictionary(g => g.Key, g => g.First().Text ?? "");

    // ------------------------------------------------------------------ small rules

    private IQueryable<ControlRollout> LiveRollouts(IReadOnlyCollection<int> setIds) =>
        dbContext.ControlRollouts.AsNoTracking()
            .Where(x => setIds.Contains(x.ControlSetId) && x.WorkflowState != Removed);

    /// <summary>The key's control: its highest-generation Main link (null when the key has none).</summary>
    private static ControlTaskLink? CurrentMain(IEnumerable<ControlTaskLink> keyLinks) =>
        keyLinks.Where(x => x.Part == ControlTaskPart.Main)
            .OrderByDescending(x => x.Generation).ThenByDescending(x => x.Id)
            .FirstOrDefault();

    /// <summary>Every planning of the key: all generations, Main and own points.</summary>
    private static IReadOnlyCollection<int> PlanningIdsOf(IEnumerable<ControlTaskLink> keyLinks) =>
        keyLinks.Select(x => x.ItemPlanningId).Where(x => x > 0).Distinct().ToList();

    /// <summary>A retracted round (Compliance row removed, never done) is not a round; a done one stays.</summary>
    private static List<ControlRound> Counted(IEnumerable<ControlRound> rounds) =>
        rounds.Where(x => x.Done || !x.ComplianceRemoved).ToList();

    private static PropertyLocationKind? KindOf(ControlAppliesTo appliesTo) => appliesTo switch
    {
        ControlAppliesTo.EachStable => PropertyLocationKind.Stable,
        ControlAppliesTo.EachRoom => PropertyLocationKind.Room,
        ControlAppliesTo.EachOutdoor => PropertyLocationKind.Outdoor,
        _ => null
    };

    /// <summary>The first letter of the first and of the last word of the name, upper case; one word gives one.</summary>
    private static string? Initials(string? name)
    {
        var words = (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return null;
        }

        var initials = words.Length == 1 ? $"{words[0][0]}" : $"{words[0][0]}{words[^1][0]}";
        return initials.ToUpperInvariant();
    }

    private DateTime Today() => ComplianceFutureTaskGuard.TodayInCopenhagen(UtcNow());

    private static void RequireValidPeriod(DateTime from, DateTime to)
    {
        if (from.Date > to.Date || from.Date < EarliestFrom)
        {
            throw ComplianceRequestException.BadRequest(ComplianceStatusErrors.InvalidPeriod);
        }
    }

    private async Task RequireOnAsync(CancellationToken ct)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.ModuleOff);
        }
    }
}
