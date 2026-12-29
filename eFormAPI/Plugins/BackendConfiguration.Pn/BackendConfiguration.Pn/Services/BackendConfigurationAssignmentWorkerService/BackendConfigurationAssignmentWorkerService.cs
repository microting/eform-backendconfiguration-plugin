/*
The MIT License (MIT)

Copyright (c) 2007 - 2021 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using BackendConfiguration.Pn.Services.Leder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Helpers;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.eFormCaseTemplateBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Microting.TimePlanningBase.Infrastructure.Data;
using Sentry;

namespace BackendConfiguration.Pn.Services.BackendConfigurationAssignmentWorkerService;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfigurationLocalizationService;
using Infrastructure.Models.AssignmentWorker;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

public class BackendConfigurationAssignmentWorkerService(
    IEFormCoreService coreHelper,
    UserManager<EformUser> userManager,
    IUserService userService,
    BackendConfigurationPnDbContext backendConfigurationPnDbContext,
    IBackendConfigurationLocalizationService backendConfigurationLocalizationService,
    ItemsPlanningPnDbContext itemsPlanningPnDbContext,
    TimePlanningPnDbContext timePlanningDbContext,
    CaseTemplatePnDbContext caseTemplatePnDbContext,
    BaseDbContext baseDbContext,
    ILogger<BackendConfigurationAssignmentWorkerService> logger,
    Services.CalendarAssignmentReconciliation.ICalendarAssignmentReconciliationService reconciliationService,
    ILederService leder,
    // #1384 — optional so the fixtures that build this by hand keep working.
    Services.TaskTranslation.ITaskTranslationFiller taskTranslationFiller = null,
    // Live-update hints (package 10); optional for the same reason.
    Services.LiveChanges.ILiveChanges liveChanges = null,
    // The customer's minimum Compliance version per platform; optional like the two above.
    IPluginDbOptions<BackendConfigurationBaseSettings> appSettings = null)
    : IBackendConfigurationAssignmentWorkerService
{
    // How long the workers list waits for Microting's unit versions; a slower refresh
    // finishes in the background and the list shows the stored versions meanwhile.
    internal static readonly TimeSpan UnitsRefreshTimeout = TimeSpan.FromSeconds(5);
    private static readonly object UnitsRefreshLock = new();
    private static (eFormCore.Core Core, Task Task, DateTime StartedAt)? _unitsRefresh;

    private async Task RefreshUnitsFromRemote(eFormCore.Core core)
    {
        Task refresh;
        DateTime startedAt;
        lock (UnitsRefreshLock)
        {
            // Concurrent page loads share one refresh instead of each fetching every unit. A running
            // refresh is shared until it completes (the SDK's retries end it), so two never write
            // units at the same time.
            if (_unitsRefresh is not { } running || running.Task.IsCompleted || running.Core != core)
            {
                _unitsRefresh = (core, RunUnitsRefresh(core), DateTime.UtcNow);
            }
            (_, refresh, startedAt) = _unitsRefresh.Value;
        }

        // A refresh still hanging from an earlier load is not waited for again.
        var remaining = UnitsRefreshTimeout - (DateTime.UtcNow - startedAt);
        if (remaining <= TimeSpan.Zero)
        {
            logger.LogWarning("IndexDeviceUser: refreshing the unit versions takes longer than {Timeout}; showing the stored versions",
                UnitsRefreshTimeout);
            return;
        }

        using var delayCancellation = new System.Threading.CancellationTokenSource();
        var delay = Task.Delay(remaining, delayCancellation.Token);
        if (await Task.WhenAny(refresh, delay).ConfigureAwait(false) == refresh)
        {
            await delayCancellation.CancelAsync().ConfigureAwait(false);
            return;
        }

        logger.LogWarning("IndexDeviceUser: refreshing the unit versions takes longer than {Timeout}; showing the stored versions",
            UnitsRefreshTimeout);
    }

    private async Task RunUnitsRefresh(eFormCore.Core core)
    {
        try
        {
            await core.Advanced_UnitsRefreshFromRemote().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "IndexDeviceUser: refreshing the unit versions failed");
        }
    }

    public async Task<OperationDataResult<List<PropertyAssignWorkersModel>>> GetPropertiesAssignment(List<int> propertyIds)
    {
        try
        {
            var core = await coreHelper.GetCore().ConfigureAwait(false);
            var sdkDbContext = core.DbContextHelper.GetDbContext();
            var assignWorkersModels = new List<PropertyAssignWorkersModel>();
            var query = backendConfigurationPnDbContext.PropertyWorkers.AsQueryable();
            query = query
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed);

            if (propertyIds != null && propertyIds.Any())
            {
                query = query.Where(x => propertyIds.Contains(x.PropertyId));
            }

            if (query.Count() > 0)
            {
                var listWorkerId = await query.Select(x => new PropertyWorker
                {
                    WorkerId = x.WorkerId,
                    TaskManagementEnabled = x.TaskManagementEnabled
                }).Distinct().ToListAsync().ConfigureAwait(false);
                // MED-delete B: a worker resigned more than five years ago is no longer listed.
                listWorkerId = await ResignedWorkerRetention
                    .ListedOnlyAsync(sdkDbContext, listWorkerId, x => x.WorkerId).ConfigureAwait(false);

                foreach (var workerId in listWorkerId)
                {
                    var assignments = await query
                        .Where(x => x.WorkerId == workerId.WorkerId)
                        .Select(x => new PropertyAssignmentWorkerModel
                            { PropertyId = x.PropertyId, IsChecked = true })
                        .ToListAsync().ConfigureAwait(false);

                    foreach (var assignmentWorkerModel in assignments)
                    {
                        var numberOfAssignements = await backendConfigurationPnDbContext.AreaRulePlannings
                            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                            .Where(x => x.Status)
                            .Where(x => x.PropertyId == assignmentWorkerModel.PropertyId)
                            .Where(x => x.PlanningSites.Where(y => y.WorkflowState != Constants.WorkflowStates.Removed && y.SiteId == workerId.WorkerId).Select(y => y.SiteId).Any())
                            .CountAsync().ConfigureAwait(false);

                        assignmentWorkerModel.IsLocked = numberOfAssignements > 0;
                        assignmentWorkerModel.NumberOfTasksAssigned = numberOfAssignements;

                        var siteName = await sdkDbContext.Sites
                            .Where(x => x.Id == workerId.WorkerId)
                            .Select(x => x.Name)
                            .SingleOrDefaultAsync().ConfigureAwait(false);


                        var numberOfWorkOrderCases = await backendConfigurationPnDbContext.WorkorderCases
                            .Join(backendConfigurationPnDbContext.PropertyWorkers,
                                workorderCase => workorderCase.PropertyWorkerId,
                                propertyWorker => propertyWorker.Id,
                                (workorderCase, propertyWorker) => new
                                {
                                    workorderCase.Id,
                                    workorderCase.LeadingCase,
                                    workorderCase.WorkflowState,
                                    workorderCase.LastAssignedToName,
                                    workorderCase.CaseStatusesEnum,
                                    propertyWorker.PropertyId
                                })
                            .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                            .Where(x => x.CaseStatusesEnum != CaseStatusesEnum.Completed)
                            .Where(x => x.LeadingCase == true)
                            .Where(x => x.LastAssignedToName == siteName)
                            .Where(x => x.PropertyId == assignmentWorkerModel.PropertyId)
                            .ToListAsync();

                        assignmentWorkerModel.IsLocked = assignmentWorkerModel.IsLocked ? assignmentWorkerModel.IsLocked : numberOfWorkOrderCases.Count() > 0;
                        assignmentWorkerModel.NUmberOfWorkOrderCasesAssigned = numberOfWorkOrderCases.Count();

                    }

                    assignWorkersModels.Add(new PropertyAssignWorkersModel
                        { SiteId = workerId.WorkerId, Assignments = assignments, TaskManagementEnabled = workerId.TaskManagementEnabled ?? false });
                }

                var properties = await backendConfigurationPnDbContext.Properties
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(x => new PropertyAssignmentWorkerModel { PropertyId = x.Id, IsChecked = false })
                    .ToListAsync().ConfigureAwait(false);

                foreach (var propertyAssignWorkersModel in assignWorkersModels)
                {
                    var missingProperties = properties
                        .Where(x => !propertyAssignWorkersModel.Assignments.Select(y => y.PropertyId)
                            .Contains(x.PropertyId))
                        .ToList();
                    propertyAssignWorkersModel.Assignments.AddRange(missingProperties);
                }
            }

            return new OperationDataResult<List<PropertyAssignWorkersModel>>(true, assignWorkersModels);
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            logger.LogError(ex.Message);
            logger.LogTrace(ex.StackTrace);
            return new OperationDataResult<List<PropertyAssignWorkersModel>>(false,
                $"{backendConfigurationLocalizationService.GetString("ErrorWhileObtainingAssignmentsProperties")}: {ex.Message}");
        }
    }
    public async Task<OperationDataResult<List<PropertyAssignWorkersModel>>> GetSimplePropertiesAssignment(List<int> propertyIds)
    {
        try
        {
            var core = await coreHelper.GetCore().ConfigureAwait(false);
            var sdkDbContext = core.DbContextHelper.GetDbContext();
            var assignWorkersModels = new List<PropertyAssignWorkersModel>();
            var query = backendConfigurationPnDbContext.PropertyWorkers.AsQueryable();
            query = query
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed);

            if (propertyIds != null && propertyIds.Any())
            {
                query = query.Where(x => propertyIds.Contains(x.PropertyId));
            }

            if (query.Count() > 0)
            {
                var listWorkerId = await query.Select(x => new PropertyWorker
                {
                    WorkerId = x.WorkerId,
                    TaskManagementEnabled = x.TaskManagementEnabled
                }).Distinct().ToListAsync().ConfigureAwait(false);
                // MED-delete B: a worker resigned more than five years ago is no longer listed.
                listWorkerId = await ResignedWorkerRetention
                    .ListedOnlyAsync(sdkDbContext, listWorkerId, x => x.WorkerId).ConfigureAwait(false);

                foreach (var workerId in listWorkerId)
                {
                    var assignments = await query
                        .Where(x => x.WorkerId == workerId.WorkerId)
                        .Select(x => new PropertyAssignmentWorkerModel
                            { PropertyId = x.PropertyId, IsChecked = true })
                        .ToListAsync().ConfigureAwait(false);

                    assignWorkersModels.Add(new PropertyAssignWorkersModel
                        { SiteId = workerId.WorkerId, Assignments = assignments, TaskManagementEnabled = workerId.TaskManagementEnabled ?? false });
                }

                var properties = await backendConfigurationPnDbContext.Properties
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(x => new PropertyAssignmentWorkerModel { PropertyId = x.Id, IsChecked = false })
                    .ToListAsync().ConfigureAwait(false);

                foreach (var propertyAssignWorkersModel in assignWorkersModels)
                {
                    var missingProperties = properties
                        .Where(x => !propertyAssignWorkersModel.Assignments.Select(y => y.PropertyId)
                            .Contains(x.PropertyId))
                        .ToList();
                    propertyAssignWorkersModel.Assignments.AddRange(missingProperties);
                }
            }

            return new OperationDataResult<List<PropertyAssignWorkersModel>>(true, assignWorkersModels);
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            logger.LogError(ex.Message);
            logger.LogTrace(ex.StackTrace);
            return new OperationDataResult<List<PropertyAssignWorkersModel>>(false,
                $"{backendConfigurationLocalizationService.GetString("ErrorWhileObtainingAssignmentsProperties")}: {ex.Message}");
        }
    }

    public async Task<OperationResult> Create(PropertyAssignWorkersModel createModel)
    {
        var core = await coreHelper.GetCore();

        var result = await BackendConfigurationAssignmentWorkerServiceHelper
            .Create(createModel, core, userService, backendConfigurationPnDbContext,
                caseTemplatePnDbContext, backendConfigurationLocalizationService)
            .ConfigureAwait(false);

        return new OperationResult(result.Success, backendConfigurationLocalizationService.GetString(result.Message));
    }

    public async Task<OperationResult> Assign(PropertyAssignWorkersModel model)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var result = await PropertyWorkerAssignHelper.AssignAsync(model, core, userService,
            backendConfigurationPnDbContext, caseTemplatePnDbContext, backendConfigurationLocalizationService, logger)
            .ConfigureAwait(false);
        return new OperationResult(result.Success, backendConfigurationLocalizationService.GetString(result.Message));
    }

    public async Task<OperationResult> Update(PropertyAssignWorkersModel updateModel)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var result = await BackendConfigurationAssignmentWorkerServiceHelper
            .Update(updateModel, core, userService, backendConfigurationPnDbContext, caseTemplatePnDbContext,
                backendConfigurationLocalizationService, itemsPlanningPnDbContext)
            .ConfigureAwait(false);

        return new OperationResult(result.Success, backendConfigurationLocalizationService.GetString(result.Message));
    }

    public async Task<OperationResult> Delete(int deviceUserId)
    {
        try
        {
            // Only the first user (lowest AspNetUsers Id) may delete a worker; everyone else,
            // admins included, is refused before anything is written.
            if (userService.UserId <= 0
                || userService.UserId != await userService.GetFirstUserIdInDb().ConfigureAwait(false))
            {
                logger.LogWarning(
                    "Delete: refused worker delete for deviceUserId {DeviceUserId} by UserId {UserId}",
                    deviceUserId, userService.UserId);
                return new OperationResult(false,
                    backendConfigurationLocalizationService.GetString("OnlyTheFirstUserCanDeleteWorkers"));
            }

            var core = await coreHelper.GetCore().ConfigureAwait(false);
            var sdkDbContext = core.DbContextHelper.GetDbContext();
            var propertyWorkers = await backendConfigurationPnDbContext.PropertyWorkers
                .Where(x => x.WorkerId == deviceUserId)
                .ToListAsync().ConfigureAwait(false);
            var site = await sdkDbContext.Sites
                .Where(x => x.Id == deviceUserId)
                .SingleOrDefaultAsync().ConfigureAwait(false);

            // Authoritative backend block, checked before any write: the same rule as the
            // resign refusal and the UI lock (IsLocked). A worker named on an active event of any
            // property the cleanup below touches (every property link, removed ones included), or
            // reached by a live worker tag on an active event of a property they are still linked
            // to, cannot be deleted.
            var touchedPropertyIds = propertyWorkers.Select(x => x.PropertyId).Distinct().ToList();
            var linkedPropertyIds = propertyWorkers
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => x.PropertyId)
                .ToList();
            var workerTagIds = await sdkDbContext.SiteTags
                .Where(x => x.SiteId == deviceUserId && x.TagId != null)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Where(x => x.Tag.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => (int)x.TagId!)
                .ToListAsync().ConfigureAwait(false);
            var stillAssigned =
                await BackendConfigurationAssignmentWorkerServiceHelper
                    .ActiveEventsAssignedTo(backendConfigurationPnDbContext, deviceUserId, [])
                    .AnyAsync(x => touchedPropertyIds.Contains(x.PropertyId)).ConfigureAwait(false)
                || await BackendConfigurationAssignmentWorkerServiceHelper
                    .ActiveEventsAssignedTo(backendConfigurationPnDbContext, deviceUserId, workerTagIds)
                    .AnyAsync(x => linkedPropertyIds.Contains(x.PropertyId)).ConfigureAwait(false);
            if (stillAssigned)
            {
                logger.LogWarning(
                    "Delete: refused worker delete for deviceUserId {DeviceUserId}: still assigned to active events",
                    deviceUserId);
                return new OperationResult(false,
                    backendConfigurationLocalizationService.GetString(
                        BackendConfigurationAssignmentWorkerServiceHelper.WorkerStillAssignedToEventsCannotDeleteKey));
            }

            // Worker deleted: the site's Leder flag is revoked after every refusal and before any
            // delete. Not in a transaction with the cleanup: if the delete then fails, the flag is gone and an admin
            // re-ticks Leder.
            await LederAssignmentStore.RevokeSiteAsync(backendConfigurationPnDbContext, deviceUserId, userService.UserId)
                .ConfigureAwait(false);

            foreach (var propertyAssignment in propertyWorkers)
            {
                var property = await backendConfigurationPnDbContext.Properties
                    .Where(x => x.Id == propertyAssignment.PropertyId)
                    .SingleOrDefaultAsync().ConfigureAwait(false);

                // Clean up first, unlink after: a cleanup that throws must leave the worker
                // linked to the property, not unlinked with half its assignments left (#1376).
                await BackendConfigurationAssignmentWorkerServiceHelper
                    .DeleteAllEntriesForPropertyAssignment(propertyAssignment, core, property, sdkDbContext,
                        caseTemplatePnDbContext, backendConfigurationPnDbContext, itemsPlanningPnDbContext)
                    .ConfigureAwait(false);

                propertyAssignment.UpdatedByUserId = userService.UserId;
                await propertyAssignment.Delete(backendConfigurationPnDbContext).ConfigureAwait(false);
                if (propertyAssignment.EntityItemId != null)
                {
                    await core.EntityItemDelete((int)propertyAssignment.EntityItemId).ConfigureAwait(false);
                }

                var entityItems = await sdkDbContext.EntityItems
                    .Where(x => x.EntityGroupId == property.EntitySelectListDeviceUsers)
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .OrderBy(x => x.Name)
                    .AsNoTracking()
                    .ToListAsync().ConfigureAwait(false);

                int entityItemIncrementer = 0;
                foreach (var entity in entityItems)
                {
                    await core.EntityItemUpdate(entity.Id, entity.Name, entity.Description,
                        entity.EntityItemUid, entityItemIncrementer).ConfigureAwait(false);
                    entityItemIncrementer++;
                }
            }

            await WorkOrderHelper.RetractEform(propertyWorkers, true, core, userService.UserId, backendConfigurationPnDbContext).ConfigureAwait(false);
            await WorkOrderHelper.RetractEform(propertyWorkers, false, core, userService.UserId, backendConfigurationPnDbContext).ConfigureAwait(false);
            await WorkOrderHelper.RetractEform(propertyWorkers, false, core, userService.UserId, backendConfigurationPnDbContext).ConfigureAwait(false);
            foreach (var assignment in propertyWorkers)
            {
                await assignment.Delete(backendConfigurationPnDbContext).ConfigureAwait(false);
            }

            if (timePlanningDbContext.AssignedSites.Any(x => x.SiteId == site.MicrotingUid && x.WorkflowState != Constants.WorkflowStates.Removed))
            {
                var assignmentForDeletes = await timePlanningDbContext.AssignedSites.Where(x =>
                    x.SiteId == site.MicrotingUid && x.WorkflowState != Constants.WorkflowStates.Removed).ToListAsync().ConfigureAwait(false);

                foreach (var assignmentForDelete in assignmentForDeletes)
                {
                    await assignmentForDelete.Delete(timePlanningDbContext).ConfigureAwait(false);
                    if (assignmentForDelete.CaseMicrotingUid != null)
                    {
                        await core.CaseDelete((int) assignmentForDelete.CaseMicrotingUid).ConfigureAwait(false);
                    }
                }
            }

            // Remove the underlying SDK Site (cascades to Worker + SiteWorker, and deregisters remotely)
            // so a deleted worker does not leave an active orphan Site blocking name reuse.
            if (site != null && site.MicrotingUid.HasValue)
            {
                try
                {
                    await core.SiteDelete(site.MicrotingUid.Value).ConfigureAwait(false);
                }
                catch (Exception siteDeleteEx)
                {
                    SentrySdk.CaptureException(siteDeleteEx);
                    logger.LogError(siteDeleteEx, "Delete: core.SiteDelete failed for site MicrotingUid {Uid}", site.MicrotingUid);
                }
            }

            // The worker is gone: end its live connections (deviceUserId is the SDK Sites.Id).
            liveChanges?.RevokeSite(deviceUserId);

            return new OperationResult(true,
                backendConfigurationLocalizationService.GetString("SuccessfullyDeleteAssignmentsProperties"));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, e.Message);
            logger.LogTrace(e.StackTrace);
            return new OperationResult(false,
                $"{backendConfigurationLocalizationService.GetString("ErrorWhilDeleteAssignmentsProperties")}: {e.Message}");
        }
    }

    public async Task<OperationDataResult<List<DeviceUserModel>>> IndexDeviceUser(PropertyWorkersFiltrationModel requestModel)
    {
        if (requestModel.Sort == "MicrotingUid")
        {
            requestModel.Sort = "SiteMicrotingUid";
        }

        if (requestModel.Sort == "Name")
        {
            requestModel.Sort = "SiteName";
        }

        var safeSortFields = new List<string>
        {
            "SiteId", "EmployeeNo", "SiteName", "WorkerEmail", "PhoneNumber", "LanguageId", "ResignedAtDate",
            "SiteMicrotingUid"
        };

        if (!safeSortFields.Contains(requestModel.Sort))
        {
            requestModel.Sort = "SiteName";
        }

        try
        {
            var core = await coreHelper.GetCore().ConfigureAwait(false);
            var sdkDbContext = core.DbContextHelper.GetDbContext();
            var sitesQuery = from site in sdkDbContext.Sites
                join siteTag in sdkDbContext.SiteTags on site.Id equals siteTag.SiteId into siteTags
                join siteWorker in sdkDbContext.SiteWorkers on site.Id equals siteWorker.SiteId
                join worker in sdkDbContext.Workers on siteWorker.WorkerId equals worker.Id
                select new
                {
                    site.Name,
                    worker.EmployeeNo,
                    site.LanguageId,
                    site.Id,
                    site.MicrotingUid,
                    site.IsLocked,
                    WorkerUid = worker.MicrotingUid,
                    UserFirstName = worker.FirstName,
                    UserLastName = worker.LastName,
                    site.WorkflowState,
                    WorkerEmail = worker.Email,
                    worker.PhoneNumber,
                    site.CreatedAt,
                    site.UpdatedAt,
                    worker.Resigned,
                    worker.ResignedAtDate,
                    worker.PinCode,
                    SiteTags = site.SiteTags
                        .Where(y => y.WorkflowState != Constants.WorkflowStates.Removed)
                        .Where(y => y.Tag.WorkflowState != Constants.WorkflowStates.Removed)
                        .Select(t => (int)t.TagId)
                        .ToList()

                };
            // MED-delete B: a worker resigned more than five years ago is no longer listed (ResignedWorkerRetention.IsListed, inlined for SQL).
            var listedFrom = ResignedWorkerRetention.ListedFrom();
            var noDateBefore = ResignedWorkerRetention.NoDateBefore;
            sitesQuery = sitesQuery
                .Where(x => x.Resigned == requestModel.ShowResigned)
                .Where(x => !x.Resigned || x.ResignedAtDate == null || x.ResignedAtDate < noDateBefore
                            || x.ResignedAtDate >= listedFrom)
                .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed);

            if (requestModel.TagIds != null && requestModel.TagIds.Count > 0)
            {
                sitesQuery = sitesQuery
                    .Where(x => x.SiteTags.Any(y => requestModel.TagIds.Contains(y)));
            }

            var deviceUsers = await sitesQuery
                .Select(x => new DeviceUserModel
                {
                    CreatedAt = x.CreatedAt,
                    UpdatedAt = x.UpdatedAt,
                    UserFirstName = x.UserFirstName,
                    UserLastName = x.UserLastName,
                    EmployeeNo = x.EmployeeNo,
                    WorkerUid = x.WorkerUid,
                    LanguageId = x.LanguageId,
                    SiteId = x.Id,
                    SiteUid = x.MicrotingUid,
                    SiteName = x.Name,
                    WorkerEmail = x.WorkerEmail,
                    PhoneNumber = x.PhoneNumber,
                    Language = sdkDbContext.Languages.Where(y => y.Id == x.LanguageId).Select(y => y.Name).SingleOrDefault() ?? "Danish",
                    LanguageCode = sdkDbContext.Languages.Where(y => y.Id == x.LanguageId).Select(y => y.LanguageCode).SingleOrDefault() ?? "da",
                    IsLocked = x.IsLocked,
                    Resigned = x.Resigned,
                    ResignedAtDate = x.ResignedAtDate ?? DateTime.MinValue,
                    Tags = x.SiteTags,
                    PinCode = x.PinCode
                })
                .ToListAsync().ConfigureAwait(false);

            // The stored address, before the blanking below: the login read-back and the app versions resolve by it (a
            // phone-only worker stores its login's synthetic address), never by phone.
            var storedEmailBySiteId = deviceUsers.GroupBy(x => x.SiteId)
                .ToDictionary(g => g.Key, g => g.First().WorkerEmail);

            // A worker without an address lists "" - never the phone-only synthetic address (spec D.19).
            foreach (var deviceUser in deviceUsers.Where(x =>
                         string.IsNullOrEmpty(x.WorkerEmail) || PhoneOnlyLogin.IsSynthetic(x.WorkerEmail)))
            {
                deviceUser.WorkerEmail = "";
            }

            var timeRegistrationEnabledSites =await
                timePlanningDbContext.AssignedSites.Where(x => x.WorkflowState != Constants.WorkflowStates.Removed).ToListAsync().ConfigureAwait(false);

            // The Compliance app reports its version to Microting on every sync; fetch it once
            // when the workers page loads, as Units.eFormVersion is otherwise only written on a
            // case event. Searches, sorting and the worker pickers leave RefreshAppVersions off.
            if (requestModel.RefreshAppVersions)
            {
                await RefreshUnitsFromRemote(core).ConfigureAwait(false);
            }

            // One query per source for the whole page, not one per worker (#1335).
            var siteIds = deviceUsers.Select(x => x.SiteId).ToList();
            var unitsBySiteId = (await sdkDbContext.Units
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Where(x => x.SiteId != null && siteIds.Contains((int)x.SiteId))
                    .OrderBy(x => x.Id)
                    .ToListAsync().ConfigureAwait(false))
                .GroupBy(x => (int)x.SiteId!)
                .ToDictionary(g => g.Key, g => g.First());

            var appUsersByEmail = await LoadAppUsersByEmail(storedEmailBySiteId.Values).ConfigureAwait(false);
            var chemistrySiteIds = await LoadChemistryAccess(siteIds).ConfigureAwait(false);
            var halebidSiteIds = await LoadHalebidAccess(siteIds).ConfigureAwait(false);
            var installReports = await LoadInstallReports(siteIds).ConfigureAwait(false);
            var settings = appSettings?.Value;

            // Leder read-back: the flag of each row's own site, one query per list.
            var canSetLeder = userService.IsAdmin();
            var canEditWorkerTags = await leder.IsLederOrAdminAsync().ConfigureAwait(false);
            var lederSiteIds = await LederAssignmentStore.LiveSiteIdsAsync(backendConfigurationPnDbContext, siteIds)
                .ConfigureAwait(false);
            var adminRoleLoginIds = await BackendConfigurationAssignmentWorkerServiceHelper
                .AdminRoleUserIdsAsync(baseDbContext).ConfigureAwait(false);

            foreach (var deviceUserModel in deviceUsers)
            {
                deviceUserModel.CanSetLeder = canSetLeder;
                deviceUserModel.CanEditWorkerTags = canEditWorkerTags;
                deviceUserModel.IsLeader = lederSiteIds.Contains(deviceUserModel.SiteId);
                unitsBySiteId.TryGetValue(deviceUserModel.SiteId, out var unit);
                if (unit != null)
                {
                    deviceUserModel.Version = unit.eFormVersion;
                    deviceUserModel.OsVersion = unit.OsVersion;
                    deviceUserModel.Model = unit.Model;
                    deviceUserModel.Manufacturer = unit.Manufacturer;
                    deviceUserModel.CustomerNo = unit.CustomerNo;
                    deviceUserModel.OtpCode = unit.OtpCode;
                    deviceUserModel.UnitId = unit.MicrotingUid;
                }

                deviceUserModel.TimeRegistrationEnabled =
                    timeRegistrationEnabledSites.Any(x => x.SiteId == deviceUserModel.SiteUid);
                if (deviceUserModel.TimeRegistrationEnabled != false)
                {
                    var assignedSite = timeRegistrationEnabledSites
                        .First(x => x.SiteId == deviceUserModel.SiteUid);
                    deviceUserModel.StartMonday = assignedSite.StartMonday;
                    deviceUserModel.EndMonday = assignedSite.EndMonday;
                    deviceUserModel.BreakMonday = assignedSite.BreakMonday;
                    deviceUserModel.StartTuesday = assignedSite.StartTuesday;
                    deviceUserModel.EndTuesday = assignedSite.EndTuesday;
                    deviceUserModel.BreakTuesday = assignedSite.BreakTuesday;
                    deviceUserModel.StartWednesday = assignedSite.StartWednesday;
                    deviceUserModel.EndWednesday = assignedSite.EndWednesday;
                    deviceUserModel.BreakWednesday = assignedSite.BreakWednesday;
                    deviceUserModel.StartThursday = assignedSite.StartThursday;
                    deviceUserModel.EndThursday = assignedSite.EndThursday;
                    deviceUserModel.BreakThursday = assignedSite.BreakThursday;
                    deviceUserModel.StartFriday = assignedSite.StartFriday;
                    deviceUserModel.EndFriday = assignedSite.EndFriday;
                    deviceUserModel.BreakFriday = assignedSite.BreakFriday;
                    deviceUserModel.StartSaturday = assignedSite.StartSaturday;
                    deviceUserModel.EndSaturday = assignedSite.EndSaturday;
                    deviceUserModel.BreakSaturday = assignedSite.BreakSaturday;
                    deviceUserModel.StartSunday = assignedSite.StartSunday;
                    deviceUserModel.EndSunday = assignedSite.EndSunday;
                    deviceUserModel.BreakSunday = assignedSite.BreakSunday;
                    deviceUserModel.EnableMobileAccess = assignedSite.EnableMobileAccess;
                    // Time registration specific settings
                    deviceUserModel.UseGoogleSheetAsDefault = assignedSite.UseGoogleSheetAsDefault;
                    deviceUserModel.UseOnlyPlanHours = assignedSite.UseOnlyPlanHours;
                    deviceUserModel.AutoBreakCalculationActive = assignedSite.AutoBreakCalculationActive;
                    deviceUserModel.AllowPersonalTimeRegistration = assignedSite.AllowPersonalTimeRegistration;
                    deviceUserModel.AllowEditOfRegistrations = assignedSite.AllowEditOfRegistrations;
                    deviceUserModel.UsePunchClock = assignedSite.UsePunchClock;
                    deviceUserModel.UsePunchClockWithAllowRegisteringInHistory = assignedSite.UsePunchClockWithAllowRegisteringInHistory;
                    deviceUserModel.OverMidnight = assignedSite.OverMidnight;
                    deviceUserModel.AllowAcceptOfPlannedHours = assignedSite.AllowAcceptOfPlannedHours;
                    deviceUserModel.DaysBackInTimeAllowedEditingEnabled = assignedSite.DaysBackInTimeAllowedEditingEnabled;
                    deviceUserModel.DaysBackInTimeAllowedEditing = assignedSite.DaysBackInTimeAllowedEditing;
                    deviceUserModel.ThirdShiftActive = assignedSite.ThirdShiftActive;
                    deviceUserModel.FourthShiftActive = assignedSite.FourthShiftActive;
                    deviceUserModel.FifthShiftActive = assignedSite.FifthShiftActive;
                    deviceUserModel.IsManager = assignedSite.IsManager;
                    // deviceUserModel.ManagingTagIds = assignedSite.ManagingTagIds ?? []; // TODO: Handle ManagingTagIds separately
                }

                deviceUserModel.TaskManagementEnabled = backendConfigurationPnDbContext.PropertyWorkers.Any(x =>
                    x.WorkflowState != Constants.WorkflowStates.Removed
                    && x.WorkerId == deviceUserModel.SiteId
                    && x.TaskManagementEnabled == true);

                var propertyIds = await backendConfigurationPnDbContext.PropertyWorkers
                    .Where(x =>
                        x.WorkerId == deviceUserModel.SiteId
                        && x.WorkflowState != Constants.WorkflowStates.Removed).Select(x => x.PropertyId).ToListAsync().ConfigureAwait(false);

                var properties = backendConfigurationPnDbContext.Properties
                    .Where(x => propertyIds.Contains(x.Id))
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .OrderBy(x => x.Name)
                    .Select(x => x.Name)
                    .ToList();

                deviceUserModel.PropertyNames = string.Join(", ", properties);
                deviceUserModel.PropertyIds = propertyIds;

                var workerTagIds = deviceUserModel.Tags ?? new List<int>();
                var numberOfAssignements = await backendConfigurationPnDbContext.AreaRulePlannings
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Where(x => x.Status)
                    .Where(x => propertyIds.Contains(x.PropertyId))
                    .Where(x =>
                        x.PlanningSites.Any(y => y.WorkflowState != Constants.WorkflowStates.Removed
                                                 && y.SiteId == deviceUserModel.SiteId)
                        || x.AreaRulePlanningWorkerTags.Any(wt => wt.WorkflowState != Constants.WorkflowStates.Removed
                                                                  && workerTagIds.Contains(wt.TagId)))
                    .CountAsync().ConfigureAwait(false);

                await ReadBackLoginAsync(deviceUserModel, storedEmailBySiteId.GetValueOrDefault(deviceUserModel.SiteId),
                    adminRoleLoginIds).ConfigureAwait(false);

                // deviceUserModel.IsBackendUser = deviceUserModel.IsLocked;

                deviceUserModel.IsLocked = deviceUserModel.IsLocked ? deviceUserModel.IsLocked : numberOfAssignements > 0;

                var workOrderCases = await backendConfigurationPnDbContext.WorkorderCases
                    .Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                    .Where(x => x.CaseStatusesEnum != CaseStatusesEnum.Completed)
                    .Where(x => x.LeadingCase == true)
                    .Where(x => x.LastAssignedToName == deviceUserModel.SiteName)
                    .ToListAsync();

                deviceUserModel.IsLocked = deviceUserModel.IsLocked ? deviceUserModel.IsLocked : workOrderCases.Count > 0;
                deviceUserModel.WorkOrderCases = workOrderCases;
                deviceUserModel.HasWorkOrdersAssigned = workOrderCases.Count > 0;

                FillAppInstalls(deviceUserModel, unit, FindAppUser(appUsersByEmail,
                        storedEmailBySiteId.GetValueOrDefault(deviceUserModel.SiteId)),
                    appId => installReports.GetValueOrDefault((deviceUserModel.SiteId, appId)),
                    chemistrySiteIds.Contains(deviceUserModel.SiteId), halebidSiteIds.Contains(deviceUserModel.SiteId), settings);
            }

            if (requestModel.PropertyIds != null)
            {
                if (requestModel.PropertyIds.Any())
                {
                    deviceUsers = deviceUsers
                        .Where(x => x.PropertyIds.Any(y => requestModel.PropertyIds.Contains(y))).ToList();
                }
            }

            // Convert deviceUsers to IQueryable
            var deviceUsersQuery = deviceUsers.AsQueryable();

            try
            {
                deviceUsersQuery = QueryHelper.AddFilterAndSortToQuery(deviceUsersQuery, requestModel, new List<string> { "SiteName", "WorkerEmail", "PhoneNumber", "EmployeeNo" });
            }
            catch (Exception e)
            {
                SentrySdk.CaptureException(e);
                logger.LogError(e, e.Message);
                logger.LogTrace(e.StackTrace);
            }

            deviceUsers = deviceUsersQuery.ToList();


            return new OperationDataResult<List<DeviceUserModel>>(true, deviceUsers);
        }
        catch (Exception ex)
        {
            SentrySdk.CaptureException(ex);
            logger.LogError(ex.Message);
            logger.LogTrace(ex.StackTrace);
            return new OperationDataResult<List<DeviceUserModel>>(false, backendConfigurationLocalizationService.GetStringWithFormat("ErrorWhileGetDeviceUsers") + " " + ex.Message);
        }
    }

    /// <summary>
    /// The app-version columns of the core login (EformUser) behind a worker. The Time
    /// and Archive apps write them on every sign-in (#1335).
    /// </summary>
    private sealed record AppUserVersions(
        string UserName,
        string Email,
        string TimeVersion,
        string TimeModel,
        string TimeManufacturer,
        string TimeOsVersion,
        string ArchiveVersion,
        string ArchiveModel,
        string ArchiveManufacturer,
        string ArchiveOsVersion);

    private sealed record AppUserLookup(
        ILookup<string, AppUserVersions> ByUserName,
        ILookup<string, AppUserVersions> ByEmail);

    /// <summary>
    /// The login read-back of one Medarbejdere row: Web/Arkiv (live groups), LoginIsManaged and IsAdminLogin. One group
    /// query per row, as before; the admin-role set is loaded once per page by the caller. Without a listed address or a
    /// resolved login these stay false. IsLeader is the site's flag and is set by the caller.
    /// </summary>
    /// <param name="storedEmail">The worker's stored address before the list blanks it (a phone-only worker stores its
    /// login's synthetic address). The login is resolved by it only - never by phone, which could be another worker's
    /// login - so "Set password" (HasLogin/LoginKey) always targets this worker's own login.</param>
    private async Task ReadBackLoginAsync(DeviceUserModel deviceUserModel, string? storedEmail,
        HashSet<int> adminRoleLoginIds)
    {
        // Read-only lookup: IUserService.GetByUsernameAsync renames and saves a login it finds only by e-mail, so a list
        // load would mutate logins (and let a non-admin rename a Leder's username).
        var user = await BackendConfigurationAssignmentWorkerServiceHelper
            .FindLoginByStoredAddressAsync(userManager, storedEmail).ConfigureAwait(false);
        if (user == null)
        {
            return;
        }

        deviceUserModel.HasLogin = true;
        deviceUserModel.LoginKey = PhoneOnlyLogin.IsSynthetic(user.Email) ? user.Email : user.UserName;

        // A placeholder address lists no login: only "Set password" is read back for it, as on stable.
        if (!LederSaveRules.IsListedLoginAddress(storedEmail))
        {
            return;
        }

        // Removed groups and memberships are read too: only the managed rule (IsPluginManagedLogin) counts them. Web/Arkiv
        // and IsAdminLogin use live memberships (Helper.IsLiveMembership), the same rule as the save's M5/H2 decisions and IsAdminAsync.
        var groups = await (from securityGroupUser in baseDbContext.SecurityGroupUsers
            join securityGroup in baseDbContext.SecurityGroups on securityGroupUser.SecurityGroupId equals securityGroup.Id
            where securityGroupUser.EformUserId == user.Id
            select new
            {
                securityGroup.Name, GroupWorkflowState = securityGroup.WorkflowState,
                MembershipWorkflowState = securityGroupUser.WorkflowState
            }).ToListAsync().ConfigureAwait(false);
        var liveNames = groups
            .Where(x => BackendConfigurationAssignmentWorkerServiceHelper.IsLiveMembership(
                x.MembershipWorkflowState, x.GroupWorkflowState))
            .Select(x => x.Name).ToList();
        deviceUserModel.IsBackendUser = deviceUserModel.WebAccessEnabled =
            liveNames.Contains(BackendConfigurationAssignmentWorkerServiceHelper.EformUsersSecurityGroupName);
        deviceUserModel.ArchiveEnabled =
            liveNames.Contains(BackendConfigurationAssignmentWorkerServiceHelper.KunArkivSecurityGroupName);

        var allNames = groups.Select(x => x.Name);
        var hasAdminRole = adminRoleLoginIds.Contains(user.Id);
        deviceUserModel.LoginIsManaged = BackendConfigurationAssignmentWorkerServiceHelper
            .IsPluginManagedLogin(user.Id, hasAdminRole, allNames);
        deviceUserModel.IsAdminLogin = hasAdminRole || liveNames.Contains(
            BackendConfigurationAssignmentWorkerServiceHelper.EformAdminsSecurityGroupName,
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Loads the logins of every listed worker in one query. Matched the way
    /// <c>IUserService.GetByUsernameAsync</c> matches: UserName first, then Email,
    /// case-insensitively like the MySQL collation.
    /// </summary>
    private async Task<AppUserLookup> LoadAppUsersByEmail(IEnumerable<string?> storedEmails)
    {
        var emails = storedEmails
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct()
            .ToList();

        var users = emails.Count == 0
            ? []
            : await baseDbContext.Users
                .Where(u => emails.Contains(u.UserName) || emails.Contains(u.Email))
                .Select(u => new AppUserVersions(
                    u.UserName,
                    u.Email,
                    u.TimeRegistrationSoftwareVersion,
                    u.TimeRegistrationModel,
                    u.TimeRegistrationManufacturer,
                    u.TimeRegistrationOsVersion,
                    u.ArchiveSoftwareVersion,
                    u.ArchiveModel,
                    u.ArchiveManufacturer,
                    u.ArchiveOsVersion))
                .ToListAsync().ConfigureAwait(false);

        return new AppUserLookup(
            users.ToLookup(u => u.UserName, StringComparer.OrdinalIgnoreCase),
            users.ToLookup(u => u.Email, StringComparer.OrdinalIgnoreCase));
    }

    private static AppUserVersions FindAppUser(AppUserLookup lookup, string email)
    {
        // Same skip as the security-group lookup: a placeholder email is no login.
        if (!LederSaveRules.IsListedLoginAddress(email))
        {
            return null;
        }

        return lookup.ByUserName[email].FirstOrDefault() ?? lookup.ByEmail[email].FirstOrDefault();
    }

    /// <summary>The live PropertyWorker rows of <paramref name="siteIds"/> on live properties.</summary>
    private IQueryable<PropertyWorker> LivePropertyWorkers(List<int> siteIds)
        => from worker in backendConfigurationPnDbContext.PropertyWorkers.AsNoTracking()
           join property in backendConfigurationPnDbContext.Properties.AsNoTracking()
               on worker.PropertyId equals property.Id
           where siteIds.Contains(worker.WorkerId)
                 && worker.WorkflowState != Constants.WorkflowStates.Removed
                 && property.WorkflowState != Constants.WorkflowStates.Removed
           select worker;

    /// <summary>
    /// The workers (SDK site ids) who may use the Chemistry app: a live View or Admin
    /// permission on a property they still work on - the rule ChemicalPermissionService applies.
    /// </summary>
    private async Task<HashSet<int>> LoadChemistryAccess(List<int> siteIds)
    {
        var workerIds = await (
                from worker in LivePropertyWorkers(siteIds)
                join permission in backendConfigurationPnDbContext.ChemicalWorkerPermissions.AsNoTracking()
                    on new { worker.PropertyId, worker.WorkerId } equals new { permission.PropertyId, permission.WorkerId }
                where permission.WorkflowState != Constants.WorkflowStates.Removed
                      && (permission.View || permission.Admin)
                select worker.WorkerId)
            .Distinct().ToListAsync().ConfigureAwait(false);
        return workerIds.ToHashSet();
    }

    /// <summary>
    /// The workers (SDK site ids) who may use the Halebid (tail-bite) app: they work on a
    /// property with tail-bite enabled - the rule TailBiteSetupService.ListEnabledPropertiesAsync applies.
    /// </summary>
    private async Task<HashSet<int>> LoadHalebidAccess(List<int> siteIds)
    {
        var workerIds = await (
                from worker in LivePropertyWorkers(siteIds)
                join tailBite in backendConfigurationPnDbContext.TailBiteProperties.AsNoTracking()
                    on worker.PropertyId equals tailBite.PropertyId
                where tailBite.Enabled
                select worker.WorkerId)
            .Distinct().ToListAsync().ConfigureAwait(false);
        return workerIds.ToHashSet();
    }

    /// <summary>The newest install report (ReportInstall, #1335) of one app on one worker.</summary>
    private sealed record InstallReport(string Version, string Model, string Manufacturer, string OsVersion,
        DateTime? LastSeenAt, string Platform);

    /// <summary>
    /// The apps that report through ReportInstall, by the app_id they send. Time and Archive
    /// report on the core login instead (EformUser.TimeRegistration* / Archive*).
    /// </summary>
    private static readonly string[] ReportingAppIds =
        [DeviceAppIds.Eform, DeviceAppIds.Adhoc, DeviceAppIds.Chemistry, DeviceAppIds.Halebid];

    /// <summary>
    /// The newest live install report per (SDK site id, app_id) for the page's workers, in one
    /// query. A worker with several devices shows the one that reported last.
    /// </summary>
    private async Task<Dictionary<(int SiteId, string AppId), InstallReport>> LoadInstallReports(List<int> siteIds)
    {
        var rows = await backendConfigurationPnDbContext.DeviceTokens.AsNoTracking()
            .Where(t => siteIds.Contains(t.SdkSiteId)
                        && ReportingAppIds.Contains(t.AppId)
                        && t.WorkflowState != Constants.WorkflowStates.Removed
                        && !string.IsNullOrEmpty(t.AppVersion))
            .Select(t => new { t.SdkSiteId, t.AppId, t.AppVersion, t.DeviceModel, t.DeviceManufacturer, t.OsVersion, t.LastSeenAt, t.Platform })
            .ToListAsync().ConfigureAwait(false);

        return rows
            .GroupBy(t => (t.SdkSiteId, t.AppId))
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var t = g.MaxBy(x => x.LastSeenAt)!;
                    return new InstallReport(t.AppVersion, t.DeviceModel, t.DeviceManufacturer, t.OsVersion, t.LastSeenAt, t.Platform);
                });
    }

    private static AppInstallModel FromReport(bool hasAccess, InstallReport report) => new()
    {
        HasAccess = hasAccess,
        Version = NullIfBlank(report?.Version),
        Model = NullIfBlank(report?.Model),
        Manufacturer = NullIfBlank(report?.Manufacturer),
        OsVersion = NullIfBlank(report?.OsVersion),
        Platform = NormalizePlatform(report?.Platform)
    };

    private static string NormalizePlatform(string platform) => platform?.Trim().ToLowerInvariant() switch
    {
        "android" => "android",
        "ios" => "ios",
        _ => null
    };

    private static string MinimumFor(string platform, BackendConfigurationBaseSettings settings) => platform switch
    {
        "android" => NullIfBlank(settings?.MinAppVersionAndroid)?.Trim(),
        "ios" => NullIfBlank(settings?.MinAppVersionIos)?.Trim(),
        _ => null
    };

    private static AppInstallModel FromUnit(Microting.eForm.Infrastructure.Data.Entities.Unit unit) => new()
    {
        HasAccess = true,
        Version = NullIfBlank(unit?.eFormVersion),
        Model = NullIfBlank(unit?.Model),
        Manufacturer = NullIfBlank(unit?.Manufacturer),
        OsVersion = NullIfBlank(unit?.OsVersion)
    };

    /// <summary>
    /// Fills the per-app columns. Must run after TimeRegistrationEnabled,
    /// TaskManagementEnabled and ArchiveEnabled are known - they are the access flags.
    /// </summary>
    private static void FillAppInstalls(DeviceUserModel deviceUserModel,
        Microting.eForm.Infrastructure.Data.Entities.Unit unit, AppUserVersions appUser,
        Func<string, InstallReport> reportFor, bool chemistryAccess, bool halebidAccess,
        BackendConfigurationBaseSettings settings)
    {
        // Compliance has no per-worker switch: every device user can use it, through the
        // email login (active EformUser + non-resigned Worker, see GrpcSiteResolver) or,
        // without an email, the legacy OTP pairing of the Unit every SiteCreate makes.
        // Both report a version; the newer report wins (a Unit with no UpdatedAt loses).
        var complianceReport = reportFor(DeviceAppIds.Eform);
        var unitVersion = NullIfBlank(unit?.eFormVersion);
        var reportWins = complianceReport != null
                         && (unitVersion == null || unit.UpdatedAt == null
                             || complianceReport.LastSeenAt >= unit.UpdatedAt);
        var complianceInstall = reportWins ? FromReport(true, complianceReport) : FromUnit(unit);
        deviceUserModel.ComplianceApp = WithLatest(complianceInstall, AppLatestVersions.Compliance);
        // Only an install that reported its platform can be judged; the legacy Unit row has none.
        deviceUserModel.ComplianceApp.MinimumVersion = MinimumFor(complianceInstall.Platform, settings);
        deviceUserModel.ComplianceApp.BelowMinimum =
            AppLatestVersions.IsOutdated(complianceInstall.Version, deviceUserModel.ComplianceApp.MinimumVersion);

        deviceUserModel.AdHocApp = WithLatest(
            FromReport(deviceUserModel.TaskManagementEnabled == true, reportFor(DeviceAppIds.Adhoc)), AppLatestVersions.Adhoc);
        deviceUserModel.ChemistryApp = WithLatest(
            FromReport(chemistryAccess, reportFor(DeviceAppIds.Chemistry)), AppLatestVersions.Chemistry);
        deviceUserModel.HalebidApp = WithLatest(
            FromReport(halebidAccess, reportFor(DeviceAppIds.Halebid)), AppLatestVersions.Halebid);

        deviceUserModel.TimeApp = WithLatest(new AppInstallModel
        {
            HasAccess = deviceUserModel.TimeRegistrationEnabled == true,
            Version = NullIfBlank(appUser?.TimeVersion),
            Model = NullIfBlank(appUser?.TimeModel),
            Manufacturer = NullIfBlank(appUser?.TimeManufacturer),
            OsVersion = NullIfBlank(appUser?.TimeOsVersion)
        }, AppLatestVersions.Time);

        deviceUserModel.ArchiveApp = WithLatest(new AppInstallModel
        {
            HasAccess = deviceUserModel.ArchiveEnabled,
            Version = NullIfBlank(appUser?.ArchiveVersion),
            Model = NullIfBlank(appUser?.ArchiveModel),
            Manufacturer = NullIfBlank(appUser?.ArchiveManufacturer),
            OsVersion = NullIfBlank(appUser?.ArchiveOsVersion)
        }, AppLatestVersions.Archive);
    }

    /// <summary>Adds the app's latest released version and the "Skal opdateres" flag.</summary>
    private static AppInstallModel WithLatest(AppInstallModel app, string appKey)
    {
        app.LatestVersion = AppLatestVersions.For(appKey);
        app.NeedsUpdate = AppLatestVersions.IsOutdated(app.Version, app.LatestVersion);
        return app;
    }

    private static string NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>The caller of a Medarbejdere save; every HTTP save passes one.</summary>
    private async Task<LederCaller> LederCallerAsync() =>
        new(userService.IsAdmin(), await leder.IsLederOrAdminAsync().ConfigureAwait(false), userService.UserId);

    public async Task<OperationResult> UpdateDeviceUser(DeviceUserModel deviceUserModel)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        // Live updates follow the SAVED worker row, not the result: the helper calls back right
        // after the worker (resignation, tags) is stored, and a later step such as the login
        // update can still fail. A resigned worker's connections end at once, by SDK site id
        // (no lookup that could fail); other edits tell its devices to resync (worker tags).
        var result = await BackendConfigurationAssignmentWorkerServiceHelper.UpdateDeviceUser(deviceUserModel, core,
            userService.UserId, userService, userManager, backendConfigurationPnDbContext,
            timePlanningDbContext, baseDbContext, logger, itemsPlanningPnDbContext, reconciliationService,
            taskTranslationFiller, await LederCallerAsync().ConfigureAwait(false),
            workerSaved: siteId =>
            {
                if (deviceUserModel.Resigned)
                    liveChanges?.RevokeSite(siteId);
                else
                    liveChanges?.AssignmentsChanged(siteId);
            },
            // The login is deactivated: also end its connections that carry no site (web calendar).
            loginDeactivated: loginId => liveChanges?.RevokeUser(loginId));

        return new OperationResult(result.Success, backendConfigurationLocalizationService.GetString(result.Message));
    }

    public async Task<OperationDataResult<int>> CreateDeviceUser(DeviceUserModel deviceUserModel)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var result = await BackendConfigurationAssignmentWorkerServiceHelper.CreateDeviceUser(deviceUserModel, core,
            userService.UserId,
            timePlanningDbContext, baseDbContext, userService, userManager, reconciliationService, logger,
            await LederCallerAsync().ConfigureAwait(false), backendConfigurationPnDbContext);

        return new OperationDataResult<int>(result.Success,
            backendConfigurationLocalizationService.GetString(result.Message), result.Model);
    }

    public async Task<OperationResult> UpdateSimplifiedDeviceUser(SimpleDeviceUserModel deviceUserModel)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var result = await BackendConfigurationAssignmentWorkerServiceHelper.UpdateSimplifiedDeviceUser(deviceUserModel, core,
            userService.UserId, backendConfigurationPnDbContext,
            timePlanningDbContext);

        return new OperationResult(result.Success, backendConfigurationLocalizationService.GetString(result.Message));
    }

    public async Task<OperationResult> BulkUpdateWorkerTags(WorkerTagsBulkUpdateModel model)
    {
        // D-L12: changing Medarbejdergrupper is admin/Leder-only on every plugin path.
        if (!await leder.IsLederOrAdminAsync().ConfigureAwait(false))
        {
            logger.LogWarning("BulkUpdateWorkerTags: refused for user {UserId}", userService.UserId);
            return new OperationResult(false,
                backendConfigurationLocalizationService.GetString(LederMessages.WorkerTagsRequireLeder));
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var result = await WorkerTagsBulkUpdateHelper.BulkUpdate(model, core.DbContextHelper.GetDbContext(),
            reconciliationService, logger).ConfigureAwait(false);

        if (result.Success && liveChanges != null)
        {
            foreach (var siteId in (model.SiteIds ?? []).Distinct())
                liveChanges.AssignmentsChanged(siteId);
        }

        return new OperationResult(result.Success, backendConfigurationLocalizationService.GetString(result.Message));
    }
}
