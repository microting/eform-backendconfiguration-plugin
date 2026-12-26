#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationAssignmentWorkerService;
using BackendConfigurationLocalizationService;
using CalendarAssignmentReconciliation;
using ComplianceTemplates;
using Infrastructure.Helpers;
using Infrastructure.Models;
using Infrastructure.Models.AssignmentWorker;
using Infrastructure.Models.ComplianceWorkers;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere": bulk "Tildel ejendom", "Tildel gruppe" and "Tildel sprog" (R13, spec
/// 2026-12-26-compliance-bulk-assign-r13-design.md). Under R10's lock, the call validates, runs R10's pre-check for every
/// worker at once and moves the takeovers first; then each worker is saved through the shared calls Redigér uses
/// (the shared assign service for added access, the shared assignment Update for removed access, UpdateDeviceUser for
/// groups and language). One worker's refusal is recorded and the next goes on.
/// </summary>
public sealed class ComplianceWorkerBulkService(
    ComplianceWorkerCoverageService coverage,
    IBackendConfigurationAssignmentWorkerService workers,
    BackendConfigurationPnDbContext db,
    IEFormCoreService coreHelper,
    ICalendarAssignmentReconciliationService reconciliation,
    IBackendConfigurationLocalizationService localization)
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>"Tildel ejendom": Tilføj adgang (add) or Erstat adgang (replace).</summary>
    public Task<OperationDataResult<WorkerBulkResultModel>> PropertiesAsync(WorkerBulkPropertiesModel model,
        CancellationToken ct = default) =>
        RunAsync(model.SiteIds, async () =>
        {
            ThrowIfAny(WorkerBulkRules.Validate(model.SiteIds, model.PropertyIds, model.Mode, removeAllowed: false));
            var chosen = model.PropertyIds!.Distinct().ToList();
            if (await db.Properties.CountAsync(x => chosen.Contains(x.Id) && x.WorkflowState != Removed, ct)
                    .ConfigureAwait(false) != chosen.Count)
            {
                throw ComplianceRequestException.BadRequest(ComplianceWorkerErrors.PropertyNotFound);
            }
        }, async (selected, active) =>
        {
            var mode = model.Mode!;
            var chosen = model.PropertyIds!.Distinct().ToList();
            var changes = selected
                .Select(w => (Worker: w, Lost: WorkerBulkRules.Lost(w.PropertyIds, chosen, mode)))
                .Where(x => x.Lost.Count > 0).ToList();

            // The shared Update refuses to take a property off a worker named directly on its active events: refuse
            // the whole call before anything moves.
            var direct = new List<WorkerBulkWorkerResultModel>();
            foreach (var (worker, lost) in changes)
            {
                if (await BackendConfigurationAssignmentWorkerServiceHelper.ActiveEventsAssignedTo(db, worker.SiteId, [])
                        .AnyAsync(x => lost.Contains(x.PropertyId), ct).ConfigureAwait(false))
                {
                    direct.Add(Failed(worker, localization.GetString(
                        BackendConfigurationAssignmentWorkerServiceHelper.WorkerStillAssignedToEventsCannotUnassignPropertyKey)));
                }
            }

            if (direct.Count > 0)
            {
                return Refused(direct[0].Message!, direct);
            }

            var gaps = await coverage.TakeOverAsync(
                changes.Select(x => ComplianceWorkerCoverageService.Change(x.Worker, [], x.Lost, resign: false)).ToList(),
                active, model.Takeovers, model.SkipMiljoeteam, ct, Selected(selected)).ConfigureAwait(false);
            if (gaps != null)
            {
                return Refused("", [], gaps);
            }

            var results = new List<WorkerBulkWorkerResultModel>();
            var reconcileTagIds = new HashSet<int>();
            foreach (var worker in await AfterMovesAsync(selected).ConfigureAwait(false))
            {
                var flags = (Time: worker.TimeRegistrationEnabled == true, Task: worker.TaskManagementEnabled == true);
                var assigned = await workers.Assign(new PropertyAssignWorkersModel
                {
                    SiteId = worker.SiteId, Assignments = Assignments(chosen), TaskManagementEnabled = flags.Task
                }).ConfigureAwait(false);
                if (assigned.Success && mode == WorkerBulkModes.Replace && worker.PropertyIds.Except(chosen).Any())
                {
                    assigned = await workers.Update(new PropertyAssignWorkersModel
                    {
                        SiteId = worker.SiteId, Assignments = Assignments(chosen),
                        TimeRegistrationEnabled = flags.Time, TaskManagementEnabled = flags.Task
                    }).ConfigureAwait(false);
                }

                if (chosen.Except(worker.PropertyIds).Any())
                {
                    reconcileTagIds.UnionWith(worker.Tags);
                }

                results.Add(assigned.Success ? Applied(worker, null) : Failed(worker, assigned.Message));
            }

            // A worker already in a group who got access to a property must also get the group's tasks there.
            if (reconcileTagIds.Count > 0)
            {
                await reconciliation.ReconcileEventsForWorkerTagsAsync(reconcileTagIds.ToList(), ct)
                    .ConfigureAwait(false);
            }

            return Done(results);
        });

    /// <summary>"Tildel gruppe": Tilføj (add), Erstat (replace) or Fjern (remove).</summary>
    public Task<OperationDataResult<WorkerBulkResultModel>> GroupsAsync(WorkerBulkGroupsModel model,
        CancellationToken ct = default) =>
        RunAsync(model.SiteIds, async () =>
        {
            ThrowIfAny(WorkerBulkRules.Validate(model.SiteIds, model.TagIds, model.Mode, removeAllowed: true));
            var chosen = model.TagIds!.Distinct().ToList();
            await using var sdk = await SdkAsync().ConfigureAwait(false);
            if (await sdk.Tags.CountAsync(x => chosen.Contains(x.Id) && x.WorkflowState != Removed, ct)
                    .ConfigureAwait(false) != chosen.Count)
            {
                throw ComplianceRequestException.BadRequest(ComplianceWorkerErrors.BulkGroupNotFound);
            }
        }, async (selected, active) =>
        {
            var mode = model.Mode!;
            var chosen = model.TagIds!.Distinct().ToList();
            var changes = selected
                .Select(w => ComplianceWorkerCoverageService.Change(w, WorkerBulkRules.Lost(w.Tags, chosen, mode), [],
                    resign: false))
                .Where(x => x.RemovedTagIds.Count > 0).ToList();
            var gaps = await coverage.TakeOverAsync(changes, active, model.Takeovers, model.SkipMiljoeteam, ct,
                Selected(selected)).ConfigureAwait(false);
            if (gaps != null)
            {
                return Refused("", [], gaps);
            }

            var noGroup = localization.GetString(ComplianceWorkerErrors.NoGroup);
            var results = new List<WorkerBulkWorkerResultModel>();
            foreach (var worker in await AfterMovesAsync(selected).ConfigureAwait(false))
            {
                worker.Tags = WorkerBulkRules.After(worker.Tags, chosen, mode);
                var updated = await workers.UpdateDeviceUser(worker).ConfigureAwait(false);
                results.Add(updated.Success
                    ? Applied(worker, worker.Tags.Count == 0 ? noGroup : null)
                    : Failed(worker, updated.Message));
            }

            return Done(results);
        });

    /// <summary>"Tildel sprog": the app's language for every chosen worker.</summary>
    public Task<OperationDataResult<WorkerBulkResultModel>> LanguageAsync(WorkerBulkLanguageModel model,
        CancellationToken ct = default) =>
        RunAsync(model.SiteIds, async () =>
        {
            if (model.SiteIds is not { Count: > 0 })
            {
                throw ComplianceRequestException.BadRequest(ComplianceWorkerErrors.NotFound);
            }

            await using var sdk = await SdkAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(model.LanguageCode)
                || !await sdk.Languages.AnyAsync(x => x.LanguageCode == model.LanguageCode && x.IsActive, ct)
                    .ConfigureAwait(false))
            {
                throw ComplianceRequestException.BadRequest(ComplianceWorkerErrors.BulkLanguageInvalid);
            }
        }, async (selected, _) =>
        {
            var results = new List<WorkerBulkWorkerResultModel>();
            foreach (var worker in selected)
            {
                worker.LanguageCode = model.LanguageCode;
                var updated = await workers.UpdateDeviceUser(worker).ConfigureAwait(false);
                results.Add(updated.Success ? Applied(worker, null) : Failed(worker, updated.Message));
            }

            return Done(results);
        });

    /// <summary>
    /// Validates (nothing written on a refusal), then under R10's lock reads the active workers once and hands the
    /// chosen ones, in site id order, to <paramref name="apply"/>.
    /// </summary>
    private Task<OperationDataResult<WorkerBulkResultModel>> RunAsync(List<int>? siteIds, Func<Task> validate,
        Func<List<DeviceUserModel>, List<DeviceUserModel>, Task<OperationDataResult<WorkerBulkResultModel>>> apply) =>
        coverage.LockedAsync(async () =>
        {
            await validate().ConfigureAwait(false);
            var active = await WorkerJoin.ActiveWorkersAsync(workers).ConfigureAwait(false);
            var selected = siteIds!.Distinct().Order().Select(id => WorkerJoin.Find(active, id)).ToList();
            return await apply(selected, active).ConfigureAwait(false);
        });

    /// <summary>The chosen workers read again: a takeover may have given one of them a group or a property.</summary>
    private async Task<List<DeviceUserModel>> AfterMovesAsync(List<DeviceUserModel> selected)
    {
        var active = await WorkerJoin.ActiveWorkersAsync(workers).ConfigureAwait(false);
        return selected.Select(x => WorkerJoin.Find(active, x.SiteId)).ToList();
    }

    private static List<int> Selected(List<DeviceUserModel> selected) => selected.Select(x => x.SiteId).ToList();

    private static void ThrowIfAny(List<string> errors)
    {
        if (errors.Count > 0)
        {
            throw ComplianceRequestException.BadRequest(errors);
        }
    }

    private static List<PropertyAssignmentWorkerModel> Assignments(IEnumerable<int> propertyIds) =>
        propertyIds.Select(id => new PropertyAssignmentWorkerModel { PropertyId = id, IsChecked = true }).ToList();

    private static string Name(DeviceUserModel worker) => $"{worker.UserFirstName} {worker.UserLastName}".Trim();

    private static WorkerBulkWorkerResultModel Applied(DeviceUserModel worker, string? note) =>
        new() { SiteId = worker.SiteId, Name = Name(worker), Success = true, Message = note };

    private static WorkerBulkWorkerResultModel Failed(DeviceUserModel worker, string? message) =>
        new() { SiteId = worker.SiteId, Name = Name(worker), Success = false, Message = message };

    private static OperationDataResult<WorkerBulkResultModel> Done(List<WorkerBulkWorkerResultModel> results) =>
        new(true, new WorkerBulkResultModel { Results = results });

    /// <summary>Nothing written: the refusal, with the workers it names or the coverage (R10: empty message).</summary>
    private static OperationDataResult<WorkerBulkResultModel> Refused(string message,
        List<WorkerBulkWorkerResultModel> results, WorkerCoverageModel? gaps = null) =>
        new(false, message, new WorkerBulkResultModel { Results = results, Coverage = gaps });

    private async Task<MicrotingDbContext> SdkAsync() =>
        (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();
}
