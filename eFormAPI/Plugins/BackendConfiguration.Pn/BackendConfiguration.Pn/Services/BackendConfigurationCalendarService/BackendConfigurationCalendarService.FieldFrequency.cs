namespace BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.FieldFrequency;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Dto;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using Planning = Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning;

/// <summary>
/// A round of a task whose form has fields with a frequency keeps its identity, its original date, when it is
/// moved, deleted or the series is re-patterned. Every other task takes the paths it took before.
/// </summary>
public partial class BackendConfigurationCalendarService
{
    /// <summary>A task that uses frequencies, with its form. Worked out once per action.</summary>
    private sealed record TaskRounds(AreaRulePlanning Arp, int FormId);

    /// <summary>
    /// The task's rounds when it uses frequencies, else null. A task with compliance off never reaches the SDK.
    /// When this cannot be told, the task is handled as one without frequencies, exactly as before.
    /// </summary>
    private async Task<TaskRounds> RoundsOfAsync(AreaRulePlanning arp)
    {
        if (roundFieldsService == null || arp is not { ComplianceEnabled: true }) return null;
        try
        {
            var formId = await backendConfigurationPnDbContext.FormIdOfAsync(arp);
            return formId is > 0 && await roundFieldsService.UsesFrequencies(arp, formId.Value)
                ? new TaskRounds(arp, formId.Value)
                : null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e,
                "Could not tell whether task {TaskId} has fields with a frequency; it is handled as a task without",
                arp.Id);
            return null;
        }
    }

    /// <summary><see cref="RoundsOfAsync"/> for a task the action has not loaded itself.</summary>
    private async Task<TaskRounds> LoadRoundsAsync(int arpId)
    {
        if (roundFieldsService == null) return null;
        var arp = await backendConfigurationPnDbContext.AreaRulePlannings.AsNoTracking()
            .Include(x => x.AreaRule)
            .FirstOrDefaultAsync(x => x.Id == arpId && x.WorkflowState != Constants.WorkflowStates.Removed);
        return await RoundsOfAsync(arp);
    }

    /// <summary>
    /// The round's original date for the day a client sent. That day itself for a task without frequencies, and
    /// when it cannot be worked out.
    /// </summary>
    private async Task<DateTime> OriginalDateAsync(TaskRounds rounds, DateTime shownDate)
    {
        if (rounds == null) return shownDate;
        try
        {
            return (await roundFieldsService.ToOriginalDate(rounds.Arp, rounds.FormId, shownDate)).Date;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Could not find the original date of the round of task {TaskId} shown on {Day:yyyy-MM-dd}",
                rounds.Arp.Id, shownDate);
            return shownDate;
        }
    }

    /// <summary>The round's row in any state (tracked), or null, also when it cannot be read.</summary>
    private async Task<Compliance> FindRowAsync(TaskRounds rounds, DateTime originalDate) =>
        (await TryFindRowAsync(rounds, originalDate)).Row;

    /// <summary>
    /// The round's row in any state (tracked), or null; <c>WasRead</c> is false when it could not be read, so the
    /// caller can go on as for a task without frequencies.
    /// </summary>
    private async Task<(bool WasRead, Compliance Row)> TryFindRowAsync(TaskRounds rounds, DateTime originalDate)
    {
        try
        {
            return (true, await roundFieldsService.FindRow(rounds.Arp, rounds.FormId, originalDate.Date));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Could not find the row of the {Day:yyyy-MM-dd} round of task {TaskId}; handled as before",
                originalDate, rounds.Arp.Id);
            return (false, null);
        }
    }

    /// <summary>
    /// Whether the round is completed: by its own row, in any state, for a task with frequencies; as before, the
    /// live row on that day, for other tasks. When the round's row cannot be read, as before.
    /// </summary>
    private async Task<bool> IsRoundCompletedAsync(AreaRulePlanning arp, TaskRounds rounds, DateTime roundDate)
    {
        if (rounds != null)
        {
            try
            {
                var row = await roundFieldsService.FindRow(rounds.Arp, rounds.FormId, roundDate.Date);
                if (row is not { MicrotingSdkCaseId: > 0 }) return false;
                var core = await coreHelper.GetCore().ConfigureAwait(false);
                await using var sdk = core.DbContextHelper.GetDbContext();
                return await sdk.Cases.AsNoTracking()
                    .AnyAsync(x => x.Id == row.MicrotingSdkCaseId && x.Status == 100);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e,
                    "Could not tell whether the {Day:yyyy-MM-dd} round of task {TaskId} is completed by its row; checked as before",
                    roundDate, arp.Id);
            }
        }

        return await IsTaskOccurrenceCompleted(arp.ItemPlanningId, roundDate);
    }

    /// <summary>
    /// The day a row's round is shown on: its Deadline, or, for a task with frequencies, the day its round was
    /// moved to (a row left on the round's original day). Other tasks keep their Deadline, as before.
    /// </summary>
    private async Task<DateTime> ShownDayOfRowAsync(AreaRulePlanning arp, Compliance row,
        CalendarOccurrenceException exception) =>
        exception is { IsDeleted: false, NewDate: { } movedTo } && movedTo.Date != row.Deadline.Date
                                                              && await RoundsOfAsync(arp) != null
            ? movedTo.Date
            : row.Deadline.Date;

    private Task RecalculateOpenRoundsSafelyAsync(AreaRulePlanning arp) =>
        roundFieldsService.RecalculateOpenRoundsSafely(backendConfigurationPnDbContext, arp,
            e => logger.LogError(e, "Could not work out the open rounds' fields again for task {TaskId}", arp.Id));

    /// <summary>
    /// Whether one round (<paramref name="originalDate"/>) may not be moved to <paramref name="newDay"/>, because
    /// the day belongs to another round: one is shown there, the pattern has one there (even if moved away or
    /// deleted), a row in any state has that Deadline, or a row or exception of another round has it as original
    /// date. A round can always go back to its own day, unless another round's row has that Deadline.
    /// With <paramref name="onlyRows"/> ("this and following") only another round's row on the day refuses it.
    /// </summary>
    private async Task<bool> IsDayOfAnotherRoundAsync(TaskRounds rounds, Planning planning,
        DateTime originalDate, DateTime newDay, bool onlyRows = false)
    {
        try
        {
            return await ComputeIsDayOfAnotherRoundAsync(rounds, planning, originalDate, newDay, onlyRows);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // As before: nothing is refused.
            logger.LogWarning(e, "Could not tell whether {Day:yyyy-MM-dd} is another round's day of task {TaskId}; not refused",
                newDay, rounds.Arp.Id);
            return false;
        }
    }

    private async Task<bool> ComputeIsDayOfAnotherRoundAsync(TaskRounds rounds, Planning planning,
        DateTime originalDate, DateTime newDay, bool onlyRows)
    {
        var arp = rounds.Arp;
        var roundDay = originalDate.Date;
        var day = newDay.Date;
        var rows = await backendConfigurationPnDbContext.Compliances.AsNoTracking()
            .Where(x => x.PlanningId == arp.ItemPlanningId)
            .ToListAsync();
        var exceptions = await backendConfigurationPnDbContext.CalendarOccurrenceExceptions.AsNoTracking()
            .Where(x => x.AreaRulePlanningId == arp.Id && x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        var caseIds = rows.Select(x => x.MicrotingSdkCaseId).Where(x => x > 0).Distinct().ToList();
        var caseStatuses = new Dictionary<int, int?>();
        if (caseIds.Count > 0)
        {
            var core = await coreHelper.GetCore().ConfigureAwait(false);
            await using var sdk = core.DbContextHelper.GetDbContext();
            caseStatuses = await sdk.Cases.AsNoTracking().Where(x => caseIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Status);
        }

        // Every row of the round itself, so a second (legacy) row of it does not refuse its own day.
        var roundDates = RoundFieldsService.OriginalDatesOf(rows, exceptions, caseStatuses);
        var otherRows = rows.Where(x => roundDates[x.Id] != roundDay).ToList();
        if (otherRows.Any(x => x.Deadline.Date == day)) return true;
        if (onlyRows || day == roundDay) return false;
        if (otherRows.Any(x => x.OriginalDate?.Date == day)) return true;

        if (exceptions.Where(x => x.OriginalDate.Date != roundDay)
            .Any(x => x.OriginalDate.Date == day || (!x.IsDeleted && x.NewDate?.Date == day)))
            return true;

        if (planning == null || planning.RepeatType == default) return false;
        var pattern = EnumerateOccurrences(planning, planning.StartDate.Date, day.AddDays(1),
            arp.RepeatWeekdaysCsv, arp.RepeatOrdinalWeek, arp.DayOfWeek).ToList();
        ApplyRepeatEndBound(planning, arp, pattern, day);
        return pattern.Any(x => x.Date == day);
    }

    private OperationResult AnotherRoundIsOnThatDay() =>
        new(false, localizationService.GetString("AnotherRoundOfThisTaskIsAlreadyOnThatDay"));

    /// <summary>One round moved: its open row is shown on the new day and keeps the pattern's date.</summary>
    private async Task MoveRowOfRoundAsync(TaskRounds rounds, DateTime originalDate, DateTime newDay)
    {
        var row = await FindRowAsync(rounds, originalDate);
        if (row == null || row.WorkflowState == Constants.WorkflowStates.Removed) return;
        await ReanchorRowAsync(row, newDay, originalDate, keepTimeOfDay: true);
    }

    /// <summary>
    /// Puts a round's row on <paramref name="deadlineDay"/> with <paramref name="originalDate"/> as the pattern's
    /// date. A single move keeps the row's time of day; a new pattern date does not. When saving fails the action
    /// goes on, as for a task without frequencies.
    /// </summary>
    private async Task ReanchorRowAsync(Compliance row, DateTime deadlineDay, DateTime originalDate,
        bool keepTimeOfDay)
    {
        try
        {
            await PutRowOnAsync(row, deadlineDay, originalDate, keepTimeOfDay);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e,
                "Saving compliance {ComplianceId} on {Day:yyyy-MM-dd} failed; the row is as the database has it",
                row.Id, deadlineDay);
            // The failed change must not be saved by the action's next save.
            var entry = backendConfigurationPnDbContext.Entry(row);
            entry.State = EntityState.Detached;
        }
    }

    private async Task PutRowOnAsync(Compliance row, DateTime deadlineDay, DateTime originalDate, bool keepTimeOfDay)
    {
        var kind = row.Deadline.Kind;
        var deadline = DateTime.SpecifyKind(deadlineDay.Date, kind);
        if (keepTimeOfDay) deadline = deadline.Add(row.Deadline.TimeOfDay);
        // (PlanningId, Deadline) is unique in any state: a second (legacy) row of the round already there keeps
        // the row where it is; the round is still shown on the new day by its exception.
        if (deadline != row.Deadline && await backendConfigurationPnDbContext.Compliances.AsNoTracking()
                .AnyAsync(x => x.PlanningId == row.PlanningId && x.Id != row.Id && x.Deadline == deadline))
        {
            logger.LogWarning("Compliance {ComplianceId} stays on {Deadline:yyyy-MM-dd}: another row is on {Day:yyyy-MM-dd}",
                row.Id, row.Deadline, deadline);
            return;
        }

        row.Deadline = deadline;
        row.OriginalDate = DateTime.SpecifyKind(originalDate.Date, kind);
        row.UpdatedByUserId = userService.UserId;
        await row.Update(backendConfigurationPnDbContext);
    }

    /// <summary>
    /// "This and following" overwrites the start date, so it first saves where the field cycle counts from: the
    /// cycle start in force, the shift so far plus the months (or Monday weeks) between the moved round's
    /// original and new date, and the new start date they are saved for. Not when the first round is the one
    /// moved: that starts the cycle over. Only sets the columns; the caller saves the task.
    /// </summary>
    private static void SaveFieldCycle(AreaRulePlanning arp, Planning planning, DateTime originalDate,
        DateTime newStart)
    {
        var taskStart = planning.StartDate.Date;
        if (originalDate.Date <= taskStart) return;
        var inForce = arp.FieldCycleStartDate != null && arp.FieldCycleForStartDate?.Date == taskStart;
        var cycleStart = inForce ? arp.FieldCycleStartDate!.Value.Date : taskStart;
        var shiftSoFar = inForce ? arp.FieldCycleShift ?? 0 : 0;
        arp.FieldCycleStartDate = DateTime.SpecifyKind(cycleStart, DateTimeKind.Utc);
        arp.FieldCycleShift = shiftSoFar + CycleShiftBetween(planning.RepeatType, originalDate, newStart);
        arp.FieldCycleForStartDate = DateTime.SpecifyKind(newStart.Date, DateTimeKind.Utc);
    }

    /// <summary>Calendar months for a monthly task, Monday-aligned weeks by day or week, 0 for a yearly one.</summary>
    internal static int CycleShiftBetween(RepeatType repeatType, DateTime from, DateTime to) => repeatType switch
    {
        RepeatType.Month => (to.Year - from.Year) * 12 + to.Month - from.Month,
        RepeatType.Day or RepeatType.Week => (MondayOf(to) - MondayOf(from)).Days / 7,
        _ => 0
    };

    /// <summary>
    /// For the week view: the original date of every row of the week's tasks that use frequencies (FindRow's
    /// rule, for all of them in one go). The SDK is asked only when one of the tasks has compliance on and the
    /// tenant runs with skipCloudDeploy on; then once for the setting and once for the forms' fields.
    /// </summary>
    private async Task<WeekRounds> LoadWeekRoundsAsync(IReadOnlyCollection<AreaRulePlanning> weekTasks)
    {
        if (roundFieldsService == null || coreHelper == null) return WeekRounds.None;
        var candidates = weekTasks.Where(x => x.ComplianceEnabled && x.AreaRule?.EformId is > 0).ToList();
        if (candidates.Count == 0) return WeekRounds.None;
        try
        {
            var core = await coreHelper.GetCore().ConfigureAwait(false);
            if (await core.GetSdkSetting(Settings.skipCloudDeploy).ConfigureAwait(false) != "true")
                return WeekRounds.None;

            await using var sdk = core.DbContextHelper.GetDbContext();
            var formIds = candidates.Select(x => x.AreaRule.EformId).Distinct().ToList();
            var forms = await sdk.Fields.AsNoTracking()
                .Where(x => x.FrequencyUnit != null && x.WorkflowState != Constants.WorkflowStates.Removed
                            && (formIds.Contains(x.CheckListId) || formIds.Contains(x.CheckList.ParentId)
                                || formIds.Contains(x.CheckList.Parent.ParentId)))
                .Select(x => new { x.CheckListId, x.CheckList.ParentId, GrandParentId = x.CheckList.Parent.ParentId })
                .Distinct()
                .ToListAsync();
            var formsWithFrequencies = forms.SelectMany(x => new[] { x.CheckListId, x.ParentId, x.GrandParentId })
                .ToHashSet();
            var tasks = candidates.Where(x => formsWithFrequencies.Contains(x.AreaRule.EformId)).ToList();
            if (tasks.Count == 0) return WeekRounds.None;

            var planningIds = tasks.Select(x => x.ItemPlanningId).ToHashSet();
            var taskIds = tasks.Select(x => x.Id).ToList();
            var rows = (await backendConfigurationPnDbContext.Compliances.AsNoTracking()
                    .Where(x => planningIds.Contains(x.PlanningId))
                    .ToListAsync())
                .ToLookup(x => x.PlanningId);
            var exceptions = (await backendConfigurationPnDbContext.CalendarOccurrenceExceptions.AsNoTracking()
                    .Where(x => taskIds.Contains(x.AreaRulePlanningId)
                                && x.WorkflowState != Constants.WorkflowStates.Removed)
                    .ToListAsync())
                .ToLookup(x => x.AreaRulePlanningId);
            var caseIds = rows.SelectMany(x => x).Select(x => x.MicrotingSdkCaseId).Where(x => x > 0).Distinct()
                .ToList();
            var caseStatuses = await sdk.Cases.AsNoTracking().Where(x => caseIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Status);

            var roundDates = new Dictionary<int, DateTime>();
            var shown = new List<(int PlanningId, DateTime RoundDate, DateTime ShownDay)>();
            foreach (var task in tasks)
            {
                var taskRows = rows[task.ItemPlanningId].ToList();
                var dates = RoundFieldsService.OriginalDatesOf(taskRows, exceptions[task.Id], caseStatuses);
                var movedTo = exceptions[task.Id]
                    .Where(x => !x.IsDeleted && x.NewDate != null)
                    .GroupBy(x => x.OriginalDate.Date)
                    .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Id).First().NewDate!.Value.Date);
                foreach (var row in taskRows)
                {
                    var roundDate = dates[row.Id];
                    roundDates[row.Id] = roundDate;
                    // The rows the compliance loop shows: live, or removed with a completed case.
                    var isShown = row.WorkflowState != Constants.WorkflowStates.Removed
                                  || (row.MicrotingSdkCaseId > 0
                                      && caseStatuses.GetValueOrDefault(row.MicrotingSdkCaseId) == 100);
                    if (isShown)
                    {
                        shown.Add((row.PlanningId, roundDate, movedTo.GetValueOrDefault(roundDate, row.Deadline.Date)));
                    }
                }
            }

            return new WeekRounds(roundDates, shown);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Could not match the week's rows to their rounds for property {PropertyId}",
                candidates[0].PropertyId);
            return WeekRounds.None;
        }
    }

    /// <summary>The rounds of the week's tasks that use frequencies, matched to their rows by original date.</summary>
    /// <param name="roundDates">Row id → original date, for the rows of tasks that use frequencies.</param>
    /// <param name="shownRows">Those rows the compliance loop shows, with the day their round is shown on.</param>
    private sealed class WeekRounds(
        Dictionary<int, DateTime> roundDates,
        List<(int PlanningId, DateTime RoundDate, DateTime ShownDay)> shownRows)
    {
        public static readonly WeekRounds None = new([], []);

        /// <summary>
        /// The round a row belongs to: by FindRow's rule for a task with frequencies, else OriginalDate ?? Deadline.
        /// </summary>
        public DateTime RoundDateOf(int rowId, DateTime? originalDate, DateTime deadline) =>
            (roundDates.TryGetValue(rowId, out var date) ? date : originalDate ?? deadline).Date;

        public DateTime RoundDateOf(Compliance row) => RoundDateOf(row.Id, row.OriginalDate, row.Deadline);

        /// <summary>Rounds with a row that are shown in another week than this one.</summary>
        public IEnumerable<(int PlanningId, DateTime RoundDate)> ShownOutside(DateTime weekStart, DateTime weekEnd) =>
            shownRows.Where(x => x.ShownDay < weekStart.Date || x.ShownDay > weekEnd.Date)
                .Select(x => (x.PlanningId, x.RoundDate));
    }
}
