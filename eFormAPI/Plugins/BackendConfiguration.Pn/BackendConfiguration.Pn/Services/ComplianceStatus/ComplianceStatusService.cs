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
using BackendConfiguration.Pn.Services.SharedAreas;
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
    ReportService reports,
    IControlScopeReader? controlScope = null) : IComplianceStatusService
{
    private readonly IControlScopeReader scope = controlScope ?? new ControlScopeReader(dbContext, coreHelper);

    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>A period may not start before this day.</summary>
    internal static readonly DateTime EarliestFrom = new(2000, 1, 1);

    /// <summary>Clock seam, as the report service's: a test pins "today".</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>The service as the plugin and the test fixtures register it: with the concrete report service.</summary>
    internal static ComplianceStatusService Create(IServiceProvider services) =>
        ActivatorUtilities.CreateInstance<ComplianceStatusService>(services,
            (ReportService)services
                .GetRequiredService<IBackendConfigurationComplianceReportService>(),
            services.GetService<IControlScopeReader>()
            ?? ActivatorUtilities.CreateInstance<ControlScopeReader>(services));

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
        var control = ControlScopeReader.CurrentMain(keyLinks)
                      ?? throw ComplianceRequestException.NotFound(ComplianceStatusErrors.ControlNotFound);
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var facts = await scope.FactsAsync([control], sdk, ct).ConfigureAwait(false);
        var state = facts.States[control.Id];

        var rounds = ControlScopeReader.Counted(await reports.ReadControlRoundsAsync(
                ControlScopeReader.PlanningIdsOf(keyLinks), [control.PropertyId],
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
            : await dbContext.ControlRuleHits.AsNoTracking().Where(x => x.LogbookEntryId == null)
                .Where(x => caseIds.Contains(x.MicrotingSdkCaseId) && x.WorkflowState != Removed)
                .OrderBy(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false);
        var hitTaskIds = hits.Where(x => x.AdhocTaskId != null).Select(x => x.AdhocTaskId!.Value).Distinct().ToList();
        var openTaskIds = await scope.OpenTaskIdsAsync(hitTaskIds, ct).ConfigureAwait(false);

        var siteIds = rounds.Where(x => x.WorkerSiteId != null).Select(x => x.WorkerSiteId!.Value).Distinct().ToList();
        var siteNames = siteIds.Count == 0
            ? []
            : await sdk.Sites.AsNoTracking().Where(x => siteIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        var subControls = await scope.SubControlsAsync(sdk, control.ControlTemplateId, facts.DanishLanguageId, ct)
            .ConfigureAwait(false);
        var labels = subControls.ToDictionary(x => x.FieldId, x => x.Label);
        var otherFieldIds = hits.Select(x => x.FieldId).Where(x => !labels.ContainsKey(x)).Distinct().ToList();
        foreach (var (fieldId, text) in await scope.FieldLabelsAsync(sdk, otherFieldIds, facts.DanishLanguageId, ct)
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
                        ? ControlNaming.Initials(siteNames.GetValueOrDefault(site))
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
                    // A registered round: the retry is the registration's repeat (RegisteredByName is never null).
                    // A round the app completed too (part 4b) owes none of the office's own deviation follow-ups (the
                    // repeat makes none); an office rule's follow-up it still owes.
                    // Part 4b (final review I2): a done round with an app rule's follow-up still owed has the retry
                    // too, registered or not; the retry finishes it through the rule consequences.
                    FollowUpsPending = (registrar != null && roundHits.Any(hit => ControlFollowUpRules.IsOwed(hit)
                                           && (hit.FieldRuleId > 0 || !roundHits.Any(ControlFollowUpRules.IsAppRuled))))
                                       || (round.Done && roundHits.Any(ControlFollowUpRules.IsAppOwed)),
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

        var keys = await scope.KeysAsync(setIds, null, ct).ConfigureAwait(false);

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var facts = await scope.FactsAsync(keys.Select(x => x.Main).ToList(), sdk, ct).ConfigureAwait(false);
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
        var folders = await scope.FoldersAsync(allTemplateIds, ct).ConfigureAwait(false);
        var topFolder = folders.Top;

        var controls = keys.Select(x => new StatusControl(x.Main.Id, x.SetId, x.Main.PropertyId,
                topFolder(x.Main.ControlTemplateId), x.Main.LocationKey, facts.Names[x.Main.Id],
                facts.States[x.Main.Id], ControlScopeReader.PlanningIdsOf(x.Links)))
            .ToList();

        // An "each stable / room / outdoor" template on a rollout property without a live Compliance place of the kind.
        var propertyIds = rolloutProperties.Select(x => x.PropertyId).Concat(controls.Select(x => x.PropertyId))
            .Distinct().ToList();
        var placeKinds = setTemplates.Count == 0
            ? []
            : (await SharedAreaStore.LiveAndOpen(dbContext, LocationModule.Compliance).AsNoTracking()
                    .Where(x => propertyIds.Contains(x.PropertyId))
                    .Select(x => new { x.PropertyId, x.Kind })
                    .ToListAsync(ct).ConfigureAwait(false))
                .Select(x => (x.PropertyId, x.Kind))
                .ToHashSet();
        var missing = (from template in setTemplates
                       join property in rolloutProperties on template.ControlSetId equals property.SetId
                       let kind = KindOf(template.AppliesTo)
                       where kind != null && !placeKinds.Contains((property.PropertyId, kind.Value))
                       select new MissingArea(template.ControlSetId, property.PropertyId,
                           topFolder(template.ControlTemplateId), kind.Value))
            .Distinct()
            .ToList();

        var placeIds = controls.Select(x => x.LocationKey).Where(x => x != 0).Distinct().ToList();
        var placeNames = placeIds.Count == 0
            ? []
            : await dbContext.PropertyLocations.AsNoTracking().Where(x => placeIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        var folderNames = controls.Select(x => x.FolderId).Concat(missing.Select(x => x.FolderId))
            .Where(x => x != 0).Distinct()
            .ToDictionary(x => x, x => folders.Name(x));

        var openFollowUps = await scope.OpenFollowUpsAsync(ControlScopeReader.ControlOfLink(keys), ct)
            .ConfigureAwait(false);
        var rounds = ControlScopeReader.Counted(await reports.ReadControlRoundsAsync(controls.SelectMany(x => x.PlanningIds).ToHashSet(),
            controls.Select(x => x.PropertyId).Distinct().ToList(), from, to, today, ct).ConfigureAwait(false));

        // "Udført fra kontoret": the done rounds whose case has a live office registration.
        var doneCaseIds = rounds.Where(x => x.Done && x.MicrotingSdkCaseId > 0).Select(x => x.MicrotingSdkCaseId)
            .Distinct().ToList();
        HashSet<int> officeCaseIds = doneCaseIds.Count == 0
            ? []
            : (await dbContext.ControlOfficeRegistrations.AsNoTracking()
                .Where(x => doneCaseIds.Contains(x.MicrotingSdkCaseId) && x.WorkflowState != Removed)
                .Select(x => x.MicrotingSdkCaseId)
                .ToListAsync(ct).ConfigureAwait(false)).ToHashSet();

        var shownProperties = propertyIds.ToDictionary(x => x, x => properties[x]);
        return (new StatusInput(sets, controls, rounds, openFollowUps, missing, shownProperties, folderNames, placeNames,
            today, officeCaseIds), propertyCounts);
    }

    // ------------------------------------------------------------------ small rules

    private IQueryable<ControlRollout> LiveRollouts(IReadOnlyCollection<int> setIds) =>
        dbContext.ControlRollouts.AsNoTracking()
            .Where(x => setIds.Contains(x.ControlSetId) && x.WorkflowState != Removed);

    private static PropertyLocationKind? KindOf(ControlAppliesTo appliesTo) => appliesTo switch
    {
        ControlAppliesTo.EachStable => PropertyLocationKind.Stable,
        ControlAppliesTo.EachRoom => PropertyLocationKind.Room,
        ControlAppliesTo.EachOutdoor => PropertyLocationKind.Outdoor,
        _ => null
    };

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
