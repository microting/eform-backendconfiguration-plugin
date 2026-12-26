#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfigurationAssignmentWorkerService;
using ComplianceTemplates;
using Infrastructure.Models;
using Infrastructure.Models.AssignmentWorker;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

/// <summary>
/// Gives an active worker access to properties and puts them in groups, through the same shared calls the old page
/// uses: the property assignment Update first (when access is missing), then UpdateDeviceUser on the model read again,
/// so the worker never sits in a group without access to the property and the flags the assignment wrote stay.
/// "Tildel Miljøteam" (R11) and the takeover (R10) both join this way.
/// </summary>
internal static class WorkerJoin
{
    /// <summary>The worker's model after the join. A refusal of the shared save is thrown as its (localised) message.</summary>
    public static async Task<DeviceUserModel> JoinAsync(IBackendConfigurationAssignmentWorkerService workers, int siteId,
        IReadOnlyCollection<int> propertyIds, IReadOnlyCollection<int> tagIds)
    {
        var current = await ActiveWorkerAsync(workers, siteId).ConfigureAwait(false);
        if (propertyIds.Except(current.PropertyIds).Any())
        {
            await Shared(workers.Update(new PropertyAssignWorkersModel
            {
                SiteId = siteId,
                Assignments = current.PropertyIds.Concat(propertyIds).Distinct()
                    .Select(id => new PropertyAssignmentWorkerModel { PropertyId = id, IsChecked = true }).ToList(),
                TimeRegistrationEnabled = current.TimeRegistrationEnabled == true,
                TaskManagementEnabled = current.TaskManagementEnabled == true
            })).ConfigureAwait(false);
            current = await ActiveWorkerAsync(workers, siteId).ConfigureAwait(false);
        }

        if (tagIds.Except(current.Tags).Any())
        {
            current.Tags = current.Tags.Concat(tagIds).Distinct().ToList();
            await Shared(workers.UpdateDeviceUser(current)).ConfigureAwait(false);
        }

        return current;
    }

    /// <summary>The active workers, as the old page lists them.</summary>
    public static async Task<List<DeviceUserModel>> ActiveWorkersAsync(IBackendConfigurationAssignmentWorkerService workers)
    {
        var result = await workers.IndexDeviceUser(new PropertyWorkersFiltrationModel
        {
            ShowResigned = false, PropertyIds = [], TagIds = [], RefreshAppVersions = false
        }).ConfigureAwait(false);
        if (!result.Success)
        {
            throw new InvalidOperationException(result.Message);
        }

        return result.Model;
    }

    /// <summary>The active worker, or NotFound.</summary>
    public static DeviceUserModel Find(IEnumerable<DeviceUserModel> active, int siteId) =>
        active.FirstOrDefault(x => x.SiteId == siteId)
        ?? throw ComplianceRequestException.NotFound(ComplianceWorkerErrors.NotFound);

    public static async Task<DeviceUserModel> ActiveWorkerAsync(IBackendConfigurationAssignmentWorkerService workers,
        int siteId) =>
        Find(await ActiveWorkersAsync(workers).ConfigureAwait(false), siteId);

    /// <summary>
    /// The shared save's refusal is the answer. Its message is already localised, and the localizer hands back a
    /// string that is not a key unchanged.
    /// </summary>
    public static async Task Shared(Task<OperationResult> call)
    {
        var result = await call.ConfigureAwait(false);
        if (!result.Success)
        {
            throw ComplianceRequestException.BadRequest(result.Message);
        }
    }
}
