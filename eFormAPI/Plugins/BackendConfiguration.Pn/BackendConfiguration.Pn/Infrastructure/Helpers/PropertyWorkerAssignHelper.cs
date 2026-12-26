#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Helpers;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using eFormCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.eFormCaseTemplateBase.Infrastructure.Data;
using Models.AssignmentWorker;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceWorkers;

/// <summary>
/// The shared assign service of the new view (R13, spec 2026-12-26-compliance-bulk-assign-r13-design.md): gives one
/// worker access to properties. Unlike the old Create, which the old pages keep calling unchanged, it checks the site
/// and the properties are live before any write, skips a live row, revives a removed one instead of adding a second
/// row, and removes this call's rows again when the document or work-order deploy fails.
/// </summary>
public static class PropertyWorkerAssignHelper
{
    public const string SiteNotFoundKey = ComplianceWorkerErrors.NotFound;
    public const string PropertyNotFoundKey = ComplianceWorkerErrors.PropertyNotFound;
    public const string DeployFailedKey = "ErrorWhileAssignmentsCreatingProperties";
    public const string AssignedKey = "SuccessfullyAssignmentsCreatingProperties";

    private const string Removed = Constants.WorkflowStates.Removed;
    private const string Created = Constants.WorkflowStates.Created;

    /// <param name="afterDeploy">Test seam: runs after the real deploy, so a test can force a failure there.</param>
    public static async Task<OperationResult> AssignAsync(
        PropertyAssignWorkersModel model,
        Core core,
        IUserService userService,
        BackendConfigurationPnDbContext db,
        CaseTemplatePnDbContext caseTemplateDb,
        IBackendConfigurationLocalizationService? localization,
        ILogger logger,
        Func<Task>? afterDeploy = null)
    {
        var propertyIds = model.Assignments.Select(x => x.PropertyId).Distinct().ToList();
        var sdkDbContext = core.DbContextHelper.GetDbContext();
        if (!await sdkDbContext.Sites.AnyAsync(x => x.Id == model.SiteId && x.WorkflowState != Removed)
                .ConfigureAwait(false))
        {
            return new OperationResult(false, SiteNotFoundKey);
        }

        if (await db.Properties.CountAsync(x => propertyIds.Contains(x.Id) && x.WorkflowState != Removed)
                .ConfigureAwait(false) != propertyIds.Count)
        {
            return new OperationResult(false, PropertyNotFoundKey);
        }

        var existing = await db.PropertyWorkers
            .Where(x => x.WorkerId == model.SiteId && propertyIds.Contains(x.PropertyId))
            .ToListAsync().ConfigureAwait(false);
        var written = new List<PropertyWorker>();
        foreach (var propertyId in propertyIds)
        {
            var rows = existing.Where(x => x.PropertyId == propertyId).ToList();
            if (rows.Any(x => x.WorkflowState != Removed))
            {
                continue;
            }

            // The newest removed row comes back, so the unique (PropertyId, WorkerId) index (L2) finds no new
            // duplicate. Its entity item was deleted with the unassign: the work-order deploy makes a new one.
            var revive = rows.OrderByDescending(x => x.Id).FirstOrDefault();
            if (revive != null)
            {
                revive.WorkflowState = Created;
                revive.EntityItemId = null;
                revive.TaskManagementEnabled = model.TaskManagementEnabled;
                revive.UpdatedByUserId = userService.UserId;
                await revive.Update(db).ConfigureAwait(false);
                written.Add(revive);
                continue;
            }

            var row = new PropertyWorker
            {
                WorkerId = model.SiteId,
                PropertyId = propertyId,
                TaskManagementEnabled = model.TaskManagementEnabled,
                CreatedByUserId = userService.UserId,
                UpdatedByUserId = userService.UserId
            };
            await row.Create(db).ConfigureAwait(false);
            written.Add(row);
        }

        if (written.Count == 0)
        {
            return new OperationResult(true, AssignedKey);
        }

        var writtenPropertyIds = written.Select(x => x.PropertyId).ToList();
        var documentIds = await caseTemplateDb.DocumentProperties
            .Where(x => x.WorkflowState != Removed && writtenPropertyIds.Contains(x.PropertyId))
            .Select(x => x.DocumentId).Distinct().ToListAsync().ConfigureAwait(false);
        try
        {
            await RedeployDocumentsAsync(documentIds, core, db, caseTemplateDb).ConfigureAwait(false);
            await WorkOrderHelper.WorkorderFlowDeployEform(written, core, userService, db, localization, false)
                .ConfigureAwait(false);
            if (afterDeploy != null)
            {
                await afterDeploy().ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            logger.LogError(e, "Assign: the deploy for site {SiteId} failed; removing this call's {Count} rows",
                model.SiteId, written.Count);
            await CompensateAsync(written, documentIds, core, userService, db, caseTemplateDb, logger)
                .ConfigureAwait(false);
            return new OperationResult(false, DeployFailedKey);
        }

        return new OperationResult(true, AssignedKey);
    }

    /// <summary>As the old Create: each document's cases are deleted and the document deployed to its properties again.</summary>
    private static async Task RedeployDocumentsAsync(List<int> documentIds, Core core,
        BackendConfigurationPnDbContext db, CaseTemplatePnDbContext caseTemplateDb)
    {
        foreach (var documentId in documentIds)
        {
            var documentSites = await caseTemplateDb.DocumentSites
                .Where(x => x.DocumentId == documentId && x.WorkflowState != Removed)
                .ToListAsync().ConfigureAwait(false);
            foreach (var documentSite in documentSites)
            {
                if (documentSite.SdkCaseId != 0)
                {
                    await core.CaseDelete(documentSite.SdkCaseId).ConfigureAwait(false);
                }

                await documentSite.Delete(caseTemplateDb).ConfigureAwait(false);
            }

            await DocumentHelper.DeployDocumentAsync(documentId, core, db, caseTemplateDb).ConfigureAwait(false);
        }
    }

    /// <summary>The property's device-user list numbered again after an item left it, as the shared Update does.</summary>
    private static async Task RenumberDeviceUsersAsync(int propertyId, Core core, BackendConfigurationPnDbContext db)
    {
        var groupId = await db.Properties.Where(x => x.Id == propertyId).Select(x => x.EntitySelectListDeviceUsers)
            .FirstOrDefaultAsync().ConfigureAwait(false);
        if (groupId == null)
        {
            return;
        }

        var entityItems = await core.DbContextHelper.GetDbContext().EntityItems.AsNoTracking()
            .Where(x => x.EntityGroupId == groupId && x.WorkflowState != Removed)
            .OrderBy(x => x.Name).ToListAsync().ConfigureAwait(false);
        var position = 0;
        foreach (var entity in entityItems)
        {
            await core.EntityItemUpdate(entity.Id, entity.Name, entity.Description, entity.EntityItemUid, position++)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Takes this call's rows (created or revived) away again, as the shared Update does for a removed property:
    /// work-order cases retracted, entity items deleted, rows deleted; then the documents deployed once more without them. Each step is caught on
    /// its own, so one failure does not stop the rest.
    /// </summary>
    private static async Task CompensateAsync(List<PropertyWorker> rows, List<int> documentIds, Core core,
        IUserService userService, BackendConfigurationPnDbContext db, CaseTemplatePnDbContext caseTemplateDb,
        ILogger logger)
    {
        async Task Step(string what, Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Assign compensation: {Step} failed", what);
            }
        }

        await Step("retract new work orders",
            () => WorkOrderHelper.RetractEform(rows, true, core, userService.UserId, db)).ConfigureAwait(false);
        await Step("retract work orders",
            () => WorkOrderHelper.RetractEform(rows, false, core, userService.UserId, db)).ConfigureAwait(false);
        foreach (var row in rows)
        {
            if (row.EntityItemId is { } entityItemId)
            {
                await Step($"entity item {entityItemId}", () => core.EntityItemDelete(entityItemId))
                    .ConfigureAwait(false);
            }

            await Step($"row {row.Id}", async () =>
            {
                row.UpdatedByUserId = userService.UserId;
                await row.Delete(db).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }

        foreach (var propertyId in rows.Select(x => x.PropertyId).Distinct())
        {
            await Step($"renumber the device users of property {propertyId}",
                () => RenumberDeviceUsersAsync(propertyId, core, db)).ConfigureAwait(false);
        }

        await Step("redeploy documents", () => RedeployDocumentsAsync(documentIds, core, db, caseTemplateDb))
            .ConfigureAwait(false);
    }
}
