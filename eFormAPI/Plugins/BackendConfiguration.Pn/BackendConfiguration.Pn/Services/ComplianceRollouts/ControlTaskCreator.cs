#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Enums;
using BackendConfiguration.Pn.Infrastructure.Models.TaskWizard;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using CalendarService = BackendConfiguration.Pn.Services.BackendConfigurationCalendarService.BackendConfigurationCalendarService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using MySqlConnector;
using Sentry;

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
        if (desired.Rhythm is not { } rhythm)
        {
            throw new InvalidOperationException($"A skipped control has no task: {desired.SkipReason}");
        }

        // 1. The link, as the claim on the key.
        var link = new ControlTaskLink
        {
            ControlRolloutId = rollout.Id, PropertyId = desired.PropertyId, ControlTemplateId = desired.ControlTemplateId,
            PropertyLocationId = desired.PropertyLocationId, LocationKey = desired.LocationKey, Part = desired.Part,
            Generation = generation, AreaRulePlanningId = 0, State = ControlState.NotStarted,
            LastChange = ControlChange.New, LastRunId = runId, WrittenName = desired.DanishName,
            WrittenCheckListId = desired.CheckListId, WrittenRepeatType = rhythm.RepeatType,
            WrittenRepeatEvery = rhythm.RepeatEvery, WrittenWorkerTagId = desired.WorkerTagId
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

        try
        {
            // 2. and 3. The wizard's create, with a name in every active language so nothing is machine-translated.
            var calendar = (CalendarService)calendarService;
            var startDate = DateTime.SpecifyKind(rollout.DefaultStartDate.Date, DateTimeKind.Utc);
            var (result, areaRulePlanningId) = await wizard.CreateTaskCoreAsync(new TaskWizardCreateModel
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
                return (await FailAsync(link, result.Message).ConfigureAwait(false), true);
            }

            // 4. The calendar's rows, by id.
            await writer.WriteAsync(areaRulePlanningId, startDate, rhythm.RepeatType, rollout.StartHour,
                rollout.Duration, desired.WorkerTagId, ct).ConfigureAwait(false);

            // 5. The ids on the link.
            link.AreaRulePlanningId = areaRulePlanningId;
            link.ItemPlanningId = await dbContext.AreaRulePlannings.AsNoTracking()
                .Where(x => x.Id == areaRulePlanningId).Select(x => x.ItemPlanningId)
                .FirstAsync(ct).ConfigureAwait(false);
            await link.Update(dbContext).ConfigureAwait(false);
            return (link, true);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "Control task for link {LinkId} could not be created", link.Id);
            // A failed save leaves its rows tracked, and the next save would replay them: keep only the link.
            dbContext.ChangeTracker.Clear();
            dbContext.Attach(link);
            return (await FailAsync(link, e.Message).ConfigureAwait(false), true);
        }
    }

    private async Task<ControlTaskLink> FailAsync(ControlTaskLink link, string? message)
    {
        var text = string.IsNullOrWhiteSpace(message) ? "Opgaven kunne ikke oprettes" : message;
        link.PendingChange = text.Length > MessageMaxLength ? text[..MessageMaxLength] : text;
        await link.Update(dbContext).ConfigureAwait(false);
        return link;
    }
}
