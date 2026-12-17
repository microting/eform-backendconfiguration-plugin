#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using CalendarService = BackendConfiguration.Pn.Services.BackendConfigurationCalendarService.BackendConfigurationCalendarService;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>
/// What the calendar's CreateTask writes after the wizard (calendar :1883-1907), for a task found by its id: the
/// rule's weekday on the AreaRulePlanning and the Planning, the calendar row (first board, the rollout's hour and
/// length) and the one worker group. No reconcile: the task is inactive.
/// </summary>
internal sealed class ControlTaskWriter(
    BackendConfigurationPnDbContext dbContext,
    ItemsPlanningPnDbContext itemsPlanningDbContext,
    IBackendConfigurationCalendarService calendarService,
    IUserService userService)
{
    private const int MonthType = 3;
    private const int YearType = 4;

    internal async Task WriteAsync(int areaRulePlanningId, DateTime startDate, int repeatType, double startHour,
        double duration, int workerTagId, CancellationToken ct)
    {
        var calendar = (CalendarService)calendarService;
        var arp = await dbContext.AreaRulePlannings.FirstAsync(x => x.Id == areaRulePlanningId, ct).ConfigureAwait(false);

        // As the calendar dialog sends them: no weekday list or ordinal, the start's day for a monthly or yearly rule.
        arp.RepeatWeekdaysCsv = null;
        arp.RepeatOrdinalWeek = null;
        arp.DayOfMonth = repeatType is MonthType or YearType ? startDate.Day : 0;
        var weekdayWritten = CalendarService.ApplyRuleWeekday(arp, repeatType, startDate,
            anchorMoved: false, storedDayOfWeek: null);
        await arp.Update(dbContext).ConfigureAwait(false);

        var planning = await itemsPlanningDbContext.Plannings
            .FirstOrDefaultAsync(x => x.Id == arp.ItemPlanningId && x.WorkflowState != Constants.WorkflowStates.Removed,
                ct).ConfigureAwait(false);
        if (planning != null)
        {
            if (weekdayWritten)
            {
                planning.DayOfWeek = (DayOfWeek)arp.DayOfWeek;
            }

            calendar.SnapWeeklyNextExecutionToRule(planning, arp);
            planning.UpdatedByUserId = userService.UserId;
            await planning.Update(itemsPlanningDbContext).ConfigureAwait(false);
        }

        await new CalendarConfiguration
        {
            AreaRulePlanningId = arp.Id, StartHour = startHour, Duration = duration, BoardId = null, Color = null,
            CreatedByUserId = userService.UserId, UpdatedByUserId = userService.UserId
        }.Create(dbContext).ConfigureAwait(false);
        await new AreaRulePlanningWorkerTag
        {
            AreaRulePlanningId = arp.Id, TagId = workerTagId,
            CreatedByUserId = userService.UserId, UpdatedByUserId = userService.UserId
        }.Create(dbContext).ConfigureAwait(false);
    }
}
