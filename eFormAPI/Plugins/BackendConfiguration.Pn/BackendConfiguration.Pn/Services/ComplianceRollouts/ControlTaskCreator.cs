#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Enums;
using BackendConfiguration.Pn.Infrastructure.Models.TaskWizard;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using MySqlConnector;
using Sentry;
using CalendarService = BackendConfiguration.Pn.Services.BackendConfigurationCalendarService.BackendConfigurationCalendarService;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>
/// Makes the task of one control (spec section 5, steps 1-5): the link first, so its unique key stops a second
/// click, tab or pod; then the wizard's create, which hands back the new task's id; then the calendar's rows by that
/// id; then the ids and what was written on the link.
/// </summary>
internal sealed class ControlTaskCreator(
    BackendConfigurationPnDbContext dbContext,
    ITaskWizardCoreCreator wizard,
    IBackendConfigurationCalendarService calendarService,
    ControlTaskWriter writer,
    IBackendConfigurationTaskWizardService taskWizardService,
    IBackendConfigurationLocalizationService localization,
    ILogger<ControlTaskCreator> logger)
{
    /// <summary>PendingChange is varchar(1000).</summary>
    private const int MessageMaxLength = 1000;

    /// <summary>
    /// Returns the link in its final state. A lost unique-key race returns the winner's link with Created = false.
    /// When the task could not be made the link is kept (Created = true, AreaRulePlanningId 0) with the reason in
    /// PendingChange, for the next run to adopt or create.
    /// </summary>
    internal async Task<(ControlTaskLink Link, bool Created)> CreateAsync(ControlRollout rollout, DesiredControl desired,
        int runId, int generation, CancellationToken ct)
    {
        var rhythm = RhythmOf(desired);

        // 1. The link, as the claim on the key.
        var link = new ControlTaskLink
        {
            ControlRolloutId = rollout.Id, PropertyId = desired.PropertyId, ControlTemplateId = desired.ControlTemplateId,
            PropertyLocationId = desired.PropertyLocationId, LocationKey = desired.LocationKey, Part = desired.Part,
            Generation = generation, AreaRulePlanningId = 0, State = ControlState.NotStarted,
            LastChange = ControlChange.New, LastRunId = runId, WrittenName = desired.DanishName,
            WrittenCheckListId = desired.CheckListId, WrittenRepeatType = rhythm.RepeatType,
            WrittenRepeatEvery = rhythm.RepeatEvery, WrittenWorkerTagId = desired.WorkerTagId,
            PlannedStartDate = PlannedOf(desired)
        };
        try
        {
            await link.Create(dbContext).ConfigureAwait(false);
        }
        catch (DbUpdateException e) when (e.InnerException is MySqlException
                                          { ErrorCode: MySqlErrorCode.DuplicateKeyEntry })
        {
            // A failed save leaves our row Added, and the next save would replay it.
            dbContext.Entry(link).State = EntityState.Detached;
            var winner = await dbContext.ControlTaskLinks.AsNoTracking()
                .FirstAsync(x => x.PropertyId == desired.PropertyId && x.ControlTemplateId == desired.ControlTemplateId
                                 && x.LocationKey == desired.LocationKey && x.Part == desired.Part
                                 && x.Generation == generation, ct)
                .ConfigureAwait(false);
            return (winner, false);
        }

        return (await CreateTaskAsync(rollout, desired, link, runId, ct).ConfigureAwait(false), true);
    }

    /// <summary>
    /// Steps 2-5 on a link that has no task: the wizard's create, the calendar's rows and the ids on the link, with
    /// the Written* values of <paramref name="desired"/>. Used by <see cref="CreateAsync"/> and by crash adoption when
    /// no orphan is found. <paramref name="link"/> must be tracked. On failure the link keeps AreaRulePlanningId 0 and
    /// a fixed message in PendingChange; the exception itself goes only to Sentry and the log. A task the wizard made
    /// before the failure is deleted again, so the link is never left beside a task it does not point at; should that
    /// delete fail too, the next run's crash adoption finds the task.
    /// </summary>
    internal async Task<ControlTaskLink> CreateTaskAsync(ControlRollout rollout, DesiredControl desired,
        ControlTaskLink link, int runId, CancellationToken ct)
    {
        var rhythm = RhythmOf(desired);
        link.WrittenName = desired.DanishName;
        link.WrittenCheckListId = desired.CheckListId;
        link.WrittenRepeatType = rhythm.RepeatType;
        link.WrittenRepeatEvery = rhythm.RepeatEvery;
        link.WrittenWorkerTagId = desired.WorkerTagId;
        link.PlannedStartDate = PlannedOf(desired);
        link.LastRunId = runId;
        var areaRulePlanningId = 0;
        try
        {
            // 2. and 3. The wizard's create, with a name in every active language so nothing is machine-translated.
            var calendar = (CalendarService)calendarService;
            // The task's planned date (E2), or the rollout's one start date for a rollout saved without a plan.
            var startDate = PlannedOf(desired) ?? DateTime.SpecifyKind(rollout.DefaultStartDate.Date, DateTimeKind.Utc);
            OperationResult result;
            (result, areaRulePlanningId) = await wizard.CreateTaskCoreAsync(new TaskWizardCreateModel
            {
                PropertyId = desired.PropertyId,
                FolderId = await calendar.ResolveOrCreateLogbøgerFolderAsync(desired.PropertyId).ConfigureAwait(false),
                EformId = desired.CheckListId,
                Translates = desired.Names.Select(x => new Microting.eForm.Infrastructure.Models.CommonTranslationsModel
                {
                    LanguageId = x.LanguageId, Name = x.Name, Description = x.Description
                }).ToList(),
                StartDate = startDate,
                RepeatType = (RepeatType)rhythm.RepeatType,
                RepeatEvery = rhythm.RepeatEvery,
                Status = TaskWizardStatuses.NotActive,
                Sites = [],
                HasWorkerTags = true,
                ComplianceEnabled = true,
                TagIds = []
            }).ConfigureAwait(false);
            if (!result.Success || areaRulePlanningId == 0)
            {
                // The wizard's own message is localized and holds no exception text.
                return await FailAsync(link, result.Message).ConfigureAwait(false);
            }

            // 4. The calendar's rows, by id.
            await writer.WriteAsync(areaRulePlanningId, startDate, rhythm.RepeatType, rollout.StartHour,
                rollout.Duration, desired.WorkerTagId, ct).ConfigureAwait(false);

            // 5. The ids on the link.
            link.AreaRulePlanningId = areaRulePlanningId;
            link.ItemPlanningId = await dbContext.AreaRulePlannings.AsNoTracking()
                .Where(x => x.Id == areaRulePlanningId).Select(x => x.ItemPlanningId)
                .FirstAsync(ct).ConfigureAwait(false);
            link.PendingChange = null;
            await SaveAsync(link).ConfigureAwait(false);
            return link;
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "Control task for link {LinkId} could not be created", link.Id);
            // A failed save leaves its rows tracked, and the next save would replay them: keep only the link.
            dbContext.ChangeTracker.Clear();
            link.AreaRulePlanningId = 0;
            link.ItemPlanningId = 0;
            if (areaRulePlanningId != 0)
            {
                await DeleteHalfMadeTaskAsync(areaRulePlanningId, link.Id).ConfigureAwait(false);
            }

            return await FailAsync(link, localization.GetString(ComplianceRolloutErrors.TaskNotCreated))
                .ConfigureAwait(false);
        }
    }

    private static DateTime? PlannedOf(DesiredControl desired) =>
        desired.PlannedStartDate is { } date ? DateTime.SpecifyKind(date.Date, DateTimeKind.Utc) : null;

    private static ControlRhythm RhythmOf(DesiredControl desired) =>
        desired.Rhythm ?? throw new InvalidOperationException($"A skipped control has no task: {desired.SkipReason}");

    /// <summary>The wizard made the task but a later step failed: the inactive task has no rounds yet.</summary>
    private async Task DeleteHalfMadeTaskAsync(int areaRulePlanningId, int linkId)
    {
        try
        {
            var deleted = await taskWizardService.DeleteTaskDeferredRetraction(areaRulePlanningId, retractDeviceCases: false)
                .ConfigureAwait(false);
            if (!deleted.Success)
            {
                logger.LogError("Half-made control task {TaskId} of link {LinkId} could not be deleted: {Message}",
                    areaRulePlanningId, linkId, deleted.Message);
            }
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "Half-made control task {TaskId} of link {LinkId} could not be deleted",
                areaRulePlanningId, linkId);
        }
        finally
        {
            dbContext.ChangeTracker.Clear();
        }
    }

    private async Task<ControlTaskLink> FailAsync(ControlTaskLink link, string? message)
    {
        var text = string.IsNullOrWhiteSpace(message)
            ? localization.GetString(ComplianceRolloutErrors.TaskNotCreated)
            : message;
        link.PendingChange = text.Length > MessageMaxLength ? text[..MessageMaxLength] : text;
        await SaveAsync(link).ConfigureAwait(false);
        return link;
    }

    /// <summary>Saves every column of the link, whether the steps before left it tracked or not.</summary>
    private async Task SaveAsync(ControlTaskLink link)
    {
        dbContext.Entry(link).State = EntityState.Modified;
        await link.Update(dbContext).ConfigureAwait(false);
    }
}
