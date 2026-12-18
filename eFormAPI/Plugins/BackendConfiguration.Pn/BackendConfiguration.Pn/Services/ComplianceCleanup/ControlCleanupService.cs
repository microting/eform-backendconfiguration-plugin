#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Sentry;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceCleanup;

/// <summary>
/// The property delete's last step for controls. Order matters for a retry: the tasks go first and the rows that name
/// them last, so a failure leaves the link rows live and the next call finds the same work.
/// </summary>
public sealed class ControlCleanupService(
    BackendConfigurationPnDbContext dbContext,
    IBackendConfigurationTaskWizardService taskWizardService,
    IComplianceTemplateService templateService,
    IUserService userService,
    ILogger<ControlCleanupService> logger) : IControlCleanupService
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const string ProbeTag = "control-cleanup-probe";

    public async Task PropertyDeletedAsync(int propertyId, CancellationToken ct = default)
    {
        try
        {
            if (!await HasControlRowsAsync(propertyId, ct).ConfigureAwait(false))
            {
                return;
            }

            await DeleteTasksAsync(propertyId, ct).ConfigureAwait(false);
            await DeleteLinksAsync(propertyId, ct).ConfigureAwait(false);
            await DeleteRolloutPropertiesAsync(propertyId, ct).ConfigureAwait(false);
            await DeleteOwnPointsAsync(propertyId, ct).ConfigureAwait(false);
            await DeletePlacesAsync(propertyId, ct).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "ControlCleanupService: clean-up after deleting property {PropertyId} failed; a later call finishes it",
                propertyId);
        }
    }

    /// <summary>One statement over the four tables, anchored on the property's own row.</summary>
    private Task<bool> HasControlRowsAsync(int propertyId, CancellationToken ct) =>
        dbContext.Properties.AsNoTracking().TagWith(ProbeTag)
            .Where(x => x.Id == propertyId)
            .Select(x =>
                dbContext.ControlTaskLinks.Any(l => l.PropertyId == propertyId && l.WorkflowState != Removed) ||
                dbContext.ControlRolloutProperties.Any(r => r.PropertyId == propertyId && r.WorkflowState != Removed) ||
                dbContext.PropertyLocations.Any(p => p.PropertyId == propertyId && p.WorkflowState != Removed) ||
                dbContext.ControlOwnPointForms.Any(o => o.PropertyId == propertyId && o.WorkflowState != Removed))
            .FirstOrDefaultAsync(ct);

    /// <summary>Every linked task that is still live, also one in an area the property does not link.</summary>
    private async Task DeleteTasksAsync(int propertyId, CancellationToken ct)
    {
        var taskIds = await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed && x.AreaRulePlanningId > 0)
            .Where(x => dbContext.AreaRulePlannings.Any(a => a.Id == x.AreaRulePlanningId && a.WorkflowState != Removed))
            .Select(x => x.AreaRulePlanningId)
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var taskId in taskIds)
        {
            var result = await taskWizardService.DeleteTaskDeferredRetraction(taskId).ConfigureAwait(false);
            if (!result.Success)
            {
                throw new InvalidOperationException($"Task {taskId} was not deleted: {result.Message}");
            }
        }
    }

    private async Task DeleteLinksAsync(int propertyId, CancellationToken ct)
    {
        foreach (var link in await dbContext.ControlTaskLinks
                     .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed)
                     .ToListAsync(ct).ConfigureAwait(false))
        {
            link.UpdatedByUserId = userService.UserId;
            await link.Delete(dbContext).ConfigureAwait(false);
        }
    }

    private async Task DeleteRolloutPropertiesAsync(int propertyId, CancellationToken ct)
    {
        foreach (var row in await dbContext.ControlRolloutProperties
                     .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed)
                     .ToListAsync(ct).ConfigureAwait(false))
        {
            row.UpdatedByUserId = userService.UserId;
            await row.Delete(dbContext).ConfigureAwait(false);
        }
    }

    /// <summary>The own-point templates through part 2's delete (their links are gone by now), then their form rows.</summary>
    private async Task DeleteOwnPointsAsync(int propertyId, CancellationToken ct)
    {
        foreach (var form in await dbContext.ControlOwnPointForms
                     .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed)
                     .ToListAsync(ct).ConfigureAwait(false))
        {
            try
            {
                await templateService.DeleteAsync(form.ControlTemplateId, ct).ConfigureAwait(false);
            }
            catch (ComplianceRequestException e) when (e.StatusCode == StatusCodes.Status404NotFound)
            {
                // Already deleted by an earlier, partly finished call.
            }

            form.UpdatedByUserId = userService.UserId;
            await form.Delete(dbContext).ConfigureAwait(false);
        }
    }

    private async Task DeletePlacesAsync(int propertyId, CancellationToken ct)
    {
        var places = await dbContext.PropertyLocations
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        var placeIds = places.Select(x => x.Id).ToList();
        var modules = await dbContext.PropertyLocationModules
            .Where(x => placeIds.Contains(x.PropertyLocationId) && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var module in modules)
        {
            module.UpdatedByUserId = userService.UserId;
            await module.Delete(dbContext).ConfigureAwait(false);
        }

        foreach (var place in places)
        {
            place.UpdatedByUserId = userService.UserId;
            await place.Delete(dbContext).ConfigureAwait(false);
        }
    }
}
