#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationAssignmentWorkerService;
using BackendConfigurationLocalizationService;
using ComplianceTemplates;
using Infrastructure.Helpers;
using Infrastructure.Models;
using Infrastructure.Models.AssignmentWorker;
using Infrastructure.Models.ComplianceWorkers;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using CalendarAssignmentReconciliation;
using InboundMail;
using Microsoft.Extensions.Logging;
using WorkerTagMembership;
using ControlState = Microting.EformBackendConfigurationBase.Infrastructure.Const.ControlState;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere": the coverage pre-check and takeover (R10, spec
/// 2026-12-26-compliance-takeover-r10-design.md). Ophør and Redigér of the new view come through here: the server
/// recomputes the gaps, refuses while one is unresolved, then MOVES the coverage to the successors and only then runs
/// R9's unchanged save, which is the shared save of the old page. A failure halfway leaves extra coverage, never
/// missing coverage. The old page and the shared refusals are not touched (M4).
/// </summary>
public sealed class ComplianceWorkerCoverageService(
    ComplianceWorkersService workerSaves,
    IBackendConfigurationAssignmentWorkerService workers,
    BackendConfigurationPnDbContext db,
    IEFormCoreService coreHelper,
    IWorkerTagMembershipService membership,
    ICalendarAssignmentReconciliationService reconciliation,
    IBackendConfigurationLocalizationService localization,
    ILogger<ComplianceWorkerCoverageService> logger)
{
    /// <summary>
    /// Ophør and Redigér of the new view never interleave, so two admins cannot each resign one of a pair's last two
    /// members on the other's cover. The old page does not take it (M4).
    /// </summary>
    internal const string LockName = "compliance-worker-coverage";

    private const string Removed = Constants.WorkflowStates.Removed;
    private const string Created = Constants.WorkflowStates.Created;
    private const string ResignRefusalKey = "WorkerStillAssignedToEventsCannotResign";
    private static readonly StringComparer DanishNames = StringComparer.Create(new CultureInfo("da-DK"), true);

    /// <summary>Test seam: runs between the move and the shared save (a forced failure there must leave the move).</summary>
    internal Func<Task>? AfterMove { get; init; }

    /// <summary>POST workers/coverage-check: the gaps one change would leave. Writes nothing.</summary>
    public async Task<OperationDataResult<WorkerCoverageModel>> CheckAsync(WorkerCoverageCheckModel model,
        CancellationToken ct = default)
    {
        var active = await WorkerJoin.ActiveWorkersAsync(workers).ConfigureAwait(false);
        var change = Change(WorkerJoin.Find(active, model.SiteId), model.RemovedTagIds ?? [],
            model.RemovedPropertyIds ?? [], model.Resign);
        var gaps = await GapsAsync([change], ct).ConfigureAwait(false);
        return new OperationDataResult<WorkerCoverageModel>(true,
            await CoverageAsync(gaps, active, [change.SiteId], ct).ConfigureAwait(false));
    }

    /// <summary>Ophør: takeovers first, then R9's resign (UpdateDeviceUser with Resigned and no groups).</summary>
    public Task<OperationDataResult<WorkerResignResultModel>> ResignAsync(int siteId, WorkerResignModel model,
        CancellationToken ct = default)
    {
        var errors = WorkerValidation.Resign(model);
        if (errors.Count > 0)
        {
            throw ComplianceRequestException.BadRequest(errors);
        }

        return LockedAsync(() => ResignLockedAsync(siteId, model, ct));
    }

    private async Task<OperationDataResult<WorkerResignResultModel>> ResignLockedAsync(int siteId,
        WorkerResignModel model, CancellationToken ct)
    {
        var active = await WorkerJoin.ActiveWorkersAsync(workers).ConfigureAwait(false);
        var change = Change(WorkerJoin.Find(active, siteId), [], [], resign: true);
        // The shared resign refuses a worker named directly on an active event: refuse before anything moves.
        if (await BackendConfigurationAssignmentWorkerServiceHelper.ActiveEventsAssignedTo(db, siteId, [])
                .AnyAsync(ct).ConfigureAwait(false))
        {
            return new OperationDataResult<WorkerResignResultModel>(false, localization.GetString(ResignRefusalKey));
        }

        var coverage = await TakeOverAsync([change], active, model.Takeovers, model.SkipMiljoeteam, ct)
            .ConfigureAwait(false);
        if (coverage != null)
        {
            return new OperationDataResult<WorkerResignResultModel>(false, "",
                new WorkerResignResultModel { Coverage = coverage });
        }

        var resigned = await workerSaves.ResignAsync(siteId, model, ct).ConfigureAwait(false);
        return new OperationDataResult<WorkerResignResultModel>(resigned.Success, resigned.Message);
    }

    /// <summary>Redigér: takeovers for the groups and properties taken off, then R9's save.</summary>
    public Task<OperationDataResult<WorkerSaveResultModel>> UpdateAsync(int siteId, WorkerSaveModel model,
        CancellationToken ct = default) =>
        LockedAsync(() => UpdateLockedAsync(siteId, model, ct));

    private async Task<OperationDataResult<WorkerSaveResultModel>> UpdateLockedAsync(int siteId, WorkerSaveModel model,
        CancellationToken ct)
    {
        var active = await WorkerJoin.ActiveWorkersAsync(workers).ConfigureAwait(false);
        var current = WorkerJoin.Find(active, siteId);
        // R9's own validation first, so a request it refuses moves nothing.
        await workerSaves.ValidateSaveAsync(model, siteId, active, ct).ConfigureAwait(false);
        var removedPropertyIds = current.PropertyIds.Except(model.PropertyIds ?? []).ToList();
        var change = Change(current, current.Tags.Except(model.TagIds ?? []).ToList(), removedPropertyIds,
            resign: false);
        // The shared assignment refuses to take a property off a worker named directly on its active events.
        if (removedPropertyIds.Count > 0
            && await BackendConfigurationAssignmentWorkerServiceHelper.ActiveEventsAssignedTo(db, siteId, [])
                .AnyAsync(x => removedPropertyIds.Contains(x.PropertyId), ct).ConfigureAwait(false))
        {
            return new OperationDataResult<WorkerSaveResultModel>(false, localization.GetString(
                BackendConfigurationAssignmentWorkerServiceHelper.WorkerStillAssignedToEventsCannotUnassignPropertyKey));
        }

        var coverage = await TakeOverAsync([change], active, model.Takeovers, model.SkipMiljoeteam, ct)
            .ConfigureAwait(false);
        if (coverage != null)
        {
            return new OperationDataResult<WorkerSaveResultModel>(false, "",
                new WorkerSaveResultModel { SiteId = siteId, Coverage = coverage });
        }

        return await workerSaves.UpdateAsync(siteId, model, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Null when the save may go on: every gap resolved and every takeover written. Otherwise the coverage to show,
    /// and nothing has been written. R13's bulk calls pass the changes of every worker of the call (a pair is a gap only
    /// when none of them is left on it) and, in <paramref name="excludedSiteIds"/>, every selected worker: the bulk save
    /// rewrites them afterwards and would undo a takeover given to one of them. Null excludes the changed workers.
    /// </summary>
    internal async Task<WorkerCoverageModel?> TakeOverAsync(IReadOnlyCollection<CoverageChange> changes,
        List<DeviceUserModel> active, List<WorkerTakeoverModel>? takeovers, bool skipMiljoeteam, CancellationToken ct,
        IReadOnlyCollection<int>? excludedSiteIds = null)
    {
        var gaps = await GapsAsync(changes, ct).ConfigureAwait(false);
        if (gaps.Count == 0)
        {
            return null;
        }

        var leaving = changes.Select(x => x.SiteId).Concat(excludedSiteIds ?? []).ToHashSet();
        var resolution = WorkerCoverageRules.Resolve(gaps, takeovers, skipMiljoeteam, leaving,
            active.Select(x => x.SiteId).ToHashSet());
        if (resolution.Invalid)
        {
            throw ComplianceRequestException.BadRequest(ComplianceWorkerErrors.TakeoverInvalid);
        }

        if (resolution.Unresolved)
        {
            return await CoverageAsync(gaps, active, leaving, ct).ConfigureAwait(false);
        }

        // Move first: each successor gets the access and the groups before the leaving worker's save runs.
        foreach (var successor in resolution.Moves.GroupBy(x => x.SuccessorSiteId).OrderBy(x => x.Key))
        {
            await WorkerJoin.JoinAsync(workers, successor.Key, successor.Select(x => x.PropertyId).Distinct().ToList(),
                successor.Select(x => x.TagId).Distinct().ToList()).ConfigureAwait(false);
        }

        // UpdateDeviceUser reconciles only groups it adds; a successor who was in the group already and got only the
        // property access needs the group's calendar tasks deployed too.
        if (resolution.Moves.Count > 0)
        {
            await reconciliation.ReconcileEventsForWorkerTagsAsync(
                resolution.Moves.Select(x => x.TagId).Distinct().ToList(), ct).ConfigureAwait(false);
        }

        if (AfterMove != null)
        {
            await AfterMove().ConfigureAwait(false);
        }

        return null;
    }

    internal static CoverageChange Change(DeviceUserModel current, IReadOnlyCollection<int> removedTagIds,
        IReadOnlyCollection<int> removedPropertyIds, bool resign) =>
        new(current.SiteId, current.Tags, current.PropertyIds, removedTagIds, removedPropertyIds, resign);

    /// <summary>The gaps of the changes: the pairs they lose, their live members and their duties (fixed queries).</summary>
    internal async Task<List<CoverageGap>> GapsAsync(IReadOnlyCollection<CoverageChange> changes, CancellationToken ct)
    {
        var pairs = changes.SelectMany(c => WorkerCoverageRules.HeldPairs(c).Where(p => WorkerCoverageRules.Loses(c, p)))
            .Distinct().ToList();
        if (pairs.Count == 0)
        {
            return [];
        }

        var members = await membership.GetLiveMemberSiteIdsByPropertyAndTagAsync(
            pairs.Select(p => (p.PropertyId, p.TagId)).ToList(), ct).ConfigureAwait(false);
        var membersByPair = members.ToDictionary(x => new CoveragePair(x.Key.PropertyId, x.Key.TagId), x => x.Value);
        var duties = await DutiesAsync(pairs, ct).ConfigureAwait(false);
        return WorkerCoverageRules.Gaps(changes, membersByPair, duties, await MiljoeteamTagIdAsync(ct)
            .ConfigureAwait(false));
    }

    /// <summary>Open controls, rollouts, old-calendar group tasks and open Adhoc group tasks, per pair.</summary>
    private async Task<Dictionary<CoveragePair, PairDuties>> DutiesAsync(List<CoveragePair> pairs, CancellationToken ct)
    {
        var propertyIds = pairs.Select(x => x.PropertyId).Distinct().ToList();
        var tagIds = pairs.Select(x => x.TagId).Distinct().ToList();

        var controls = await db.ControlTaskLinks.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.AreaRulePlanningId > 0 && x.State != ControlState.Closed
                        && propertyIds.Contains(x.PropertyId) && tagIds.Contains(x.WrittenWorkerTagId))
            .GroupBy(x => new { x.PropertyId, TagId = x.WrittenWorkerTagId })
            .Select(g => new { g.Key.PropertyId, g.Key.TagId, Count = g.Count() })
            .ToDictionaryAsync(x => new CoveragePair(x.PropertyId, x.TagId), x => x.Count, ct).ConfigureAwait(false);
        var rollouts = await (from rp in db.ControlRolloutProperties.AsNoTracking()
                join r in db.ControlRollouts.AsNoTracking() on rp.ControlRolloutId equals r.Id
                where rp.WorkflowState != Removed && r.WorkflowState != Removed && propertyIds.Contains(rp.PropertyId)
                select new { rp.PropertyId, TagId = rp.WorkerTagId ?? r.DefaultWorkerTagId })
            .Where(x => tagIds.Contains(x.TagId))
            .GroupBy(x => new { x.PropertyId, x.TagId })
            .Select(g => new { g.Key.PropertyId, g.Key.TagId, Count = g.Count() })
            .ToDictionaryAsync(x => new CoveragePair(x.PropertyId, x.TagId), x => x.Count, ct).ConfigureAwait(false);
        var calendar = await (from wt in db.AreaRulePlanningWorkerTags.AsNoTracking()
                join arp in db.AreaRulePlannings.AsNoTracking() on wt.AreaRulePlanningId equals arp.Id
                where wt.WorkflowState != Removed && arp.WorkflowState != Removed && arp.Status
                      && tagIds.Contains(wt.TagId) && propertyIds.Contains(arp.PropertyId)
                select new { arp.PropertyId, wt.TagId, ArpId = arp.Id })
            .Distinct()
            .GroupBy(x => new { x.PropertyId, x.TagId })
            .Select(g => new { g.Key.PropertyId, g.Key.TagId, Count = g.Count() })
            .ToDictionaryAsync(x => new CoveragePair(x.PropertyId, x.TagId), x => x.Count, ct).ConfigureAwait(false);
        // Open as the Adhoc list counts it, "Til fordeling" included.
        var adhoc = await (from ga in db.AdhocTaskGroupAssignments.AsNoTracking()
                join t in db.AdhocTasks.AsNoTracking() on ga.AdhocTaskId equals t.Id
                where ga.WorkflowState != Removed && t.WorkflowState != Removed && tagIds.Contains(ga.WorkerTagId)
                      && propertyIds.Contains(t.PropertyId)
                      && (t.Status == AdhocTaskStatus.ToDistribute || t.Status == AdhocTaskStatus.InProgress
                          || ((t.Status == AdhocTaskStatus.New || t.Status == AdhocTaskStatus.Unspecified)
                              && !t.Completed && !t.Archived))
                select new { t.PropertyId, TagId = ga.WorkerTagId, TaskId = t.Id })
            .Distinct()
            .GroupBy(x => new { x.PropertyId, x.TagId })
            .Select(g => new { g.Key.PropertyId, g.Key.TagId, Count = g.Count() })
            .ToDictionaryAsync(x => new CoveragePair(x.PropertyId, x.TagId), x => x.Count, ct).ConfigureAwait(false);

        return pairs.ToDictionary(pair => pair, pair => new PairDuties(
            controls.GetValueOrDefault(pair) + calendar.GetValueOrDefault(pair) + adhoc.GetValueOrDefault(pair),
            rollouts.GetValueOrDefault(pair)));
    }

    /// <summary>The live Miljøteam group (R11: by its setting's tag id), or null while it is missing or deleted outside.</summary>
    private async Task<int?> MiljoeteamTagIdAsync(CancellationToken ct)
    {
        var tagId = await db.WorkerGroupSettings.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.Kind == WorkerGroupKind.Miljoeteam)
            .OrderBy(x => x.Id).Select(x => (int?)x.TagId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (tagId == null)
        {
            return null;
        }

        await using var sdk = await SdkAsync().ConfigureAwait(false);
        var live = await sdk.Tags.AsNoTracking().AnyAsync(x => x.Id == tagId && x.WorkflowState == Created, ct)
            .ConfigureAwait(false);
        return live ? tagId : null;
    }

    /// <summary>The gaps with their names, and every active worker but the leaving ones as candidates.</summary>
    private async Task<WorkerCoverageModel> CoverageAsync(List<CoverageGap> gaps, List<DeviceUserModel> active,
        IReadOnlyCollection<int> leavingSiteIds, CancellationToken ct)
    {
        var propertyIds = gaps.Select(x => x.Pair.PropertyId).Distinct().ToList();
        var tagIds = gaps.Select(x => x.Pair.TagId).Distinct().ToList();
        var properties = await db.Properties.AsNoTracking().Where(x => propertyIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        Dictionary<int, string> tags;
        await using (var sdk = await SdkAsync().ConfigureAwait(false))
        {
            tags = await sdk.Tags.AsNoTracking().Where(x => tagIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        }

        var candidates = active.Where(x => !leavingSiteIds.Contains(x.SiteId)).ToList();
        var candidateIds = candidates.Select(x => x.SiteId).ToList();
        var roleNames = await (from p in db.WorkerProfiles.AsNoTracking()
                join r in db.WorkerRoles.AsNoTracking() on p.RoleId equals r.Id
                where p.WorkflowState != Removed && candidateIds.Contains(p.SiteId)
                select new { p.SiteId, r.Name })
            .ToDictionaryAsync(x => x.SiteId, x => x.Name, ct).ConfigureAwait(false);

        return new WorkerCoverageModel
        {
            Gaps = gaps.Select(gap => new WorkerCoverageGapModel
            {
                PropertyId = gap.Pair.PropertyId,
                PropertyName = properties.GetValueOrDefault(gap.Pair.PropertyId) ?? "",
                TagId = gap.Pair.TagId,
                TagName = tags.GetValueOrDefault(gap.Pair.TagId) ?? "",
                Kind = gap.Required ? WorkerCoverageGapKinds.Required : WorkerCoverageGapKinds.Miljoeteam,
                OpenCount = gap.Duties.OpenCount,
                Rollouts = gap.Duties.Rollouts
            }).ToList(),
            Candidates = candidates.Select(x => new WorkerCoverageCandidateModel
            {
                SiteId = x.SiteId,
                Name = $"{x.UserFirstName} {x.UserLastName}".Trim(),
                RoleName = roleNames.GetValueOrDefault(x.SiteId),
                PropertyIds = x.PropertyIds.Distinct().ToList()
            }).OrderBy(x => x.Name, DanishNames).ToList()
        };
    }

    /// <summary>The lock every save of the new view that can leave a gap runs under (R10, and R13's bulk calls).</summary>
    internal Task<T> LockedAsync<T>(Func<Task<T>> work) =>
        InboxNamedLock.RunAsync(db, LockName, work,
            () => throw ComplianceRequestException.Conflict(ComplianceWorkerErrors.Busy), logger);

    private async Task<Microting.eForm.Infrastructure.MicrotingDbContext> SdkAsync() =>
        (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();
}
