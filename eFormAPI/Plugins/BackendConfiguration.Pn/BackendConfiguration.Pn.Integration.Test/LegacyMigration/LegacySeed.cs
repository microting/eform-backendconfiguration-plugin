#nullable enable
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Integration.Test.LegacyMigration;

/// <summary>Seeds legacy WorkorderCase chains straight into the table, bypassing every legacy service.</summary>
public static class LegacySeed
{
    public static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    public static async Task CleanLegacyAsync(BackendConfigurationPnDbContext db)
    {
        await db.Database.ExecuteSqlRawAsync(
            "SET FOREIGN_KEY_CHECKS = 0; DELETE FROM `WorkorderCaseImageVersions`; DELETE FROM `WorkorderCaseImages`; " +
            "DELETE FROM `WorkorderCaseVersions`; DELETE FROM `WorkorderCases`; SET FOREIGN_KEY_CHECKS = 1;");
        db.ChangeTracker.Clear();
    }

    /// <summary>A property worker (TaskManagement on) on a fresh property; returns its id and the property id.</summary>
    public static async Task<(int PropertyWorkerId, int PropertyId, int SiteId)> WorkerAsync(
        BackendConfigurationPnDbContext db, int? propertyId = null, int? siteId = null)
    {
        propertyId ??= (await AdhocTestKit.CreatePropertyAsync(db)).Id;
        siteId ??= AdhocTestKit.NextSiteId();
        var pw = new PropertyWorker
        {
            PropertyId = propertyId.Value,
            WorkerId = siteId.Value,
            TaskManagementEnabled = true,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
        };
        db.PropertyWorkers.Add(pw);
        await db.SaveChangesAsync();
        return (pw.Id, propertyId.Value, siteId.Value);
    }

    public static async Task<WorkorderCase> RowAsync(BackendConfigurationPnDbContext db, int propertyWorkerId,
        CaseStatusesEnum status = CaseStatusesEnum.Ongoing, Guid? groupId = null, WorkorderCase? parent = null,
        bool leading = true, int caseId = 1, string description = "Fix the gate", DateTime? updatedAt = null,
        string workflowState = Constants.WorkflowStates.Created, string? priority = "3")
    {
        var row = new WorkorderCase
        {
            GroupId = groupId,
            PropertyWorkerId = propertyWorkerId,
            CaseId = caseId,
            CaseStatusesEnum = status,
            ParentWorkorderCaseId = parent?.Id,
            Description = description,
            CaseInitiated = Now.AddDays(-40),
            LeadingCase = leading,
            Priority = priority,
            SelectedAreaName = "",
            CreatedByName = "Jane Doe",
            LastUpdatedByName = "John Roe",
            WorkflowState = workflowState,
            CreatedAt = Now.AddDays(-40),
            UpdatedAt = updatedAt ?? Now.AddDays(-1),
            Version = 1,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
        };
        db.WorkorderCases.Add(row);
        await db.SaveChangesAsync();
        return row;
    }

    public static async Task ImageAsync(BackendConfigurationPnDbContext db, int rowId, int uploadedDataId)
    {
        db.WorkorderCaseImages.Add(new WorkorderCaseImage
        {
            WorkorderCaseId = rowId,
            UploadedDataId = uploadedDataId,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedAt = Now,
            UpdatedAt = Now,
            Version = 1,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>Root, middle and newest generation; only the newest stays leading. Returns the three rows.</summary>
    public static async Task<(WorkorderCase Root, WorkorderCase Middle, WorkorderCase Newest)> WebChainAsync(
        BackendConfigurationPnDbContext db, int propertyWorkerId, Guid groupId,
        CaseStatusesEnum newestStatus = CaseStatusesEnum.Ongoing, DateTime? newestUpdatedAt = null)
    {
        var root = await RowAsync(db, propertyWorkerId, groupId: groupId, leading: false, caseId: 11);
        var middle = await RowAsync(db, propertyWorkerId, groupId: groupId, parent: root, leading: false, caseId: 12);
        var newest = await RowAsync(db, propertyWorkerId, newestStatus, groupId, middle, caseId: 13,
            updatedAt: newestUpdatedAt);
        return (root, middle, newest);
    }
}
