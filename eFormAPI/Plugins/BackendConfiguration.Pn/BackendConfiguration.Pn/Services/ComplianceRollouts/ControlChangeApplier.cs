#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Enums;
using BackendConfiguration.Pn.Infrastructure.Models.TaskList;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskListService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>A change to a control task that today's task-list rail refused; the message is the rail's own.</summary>
internal sealed class ControlChangeRefusedException(string message) : Exception(message);

/// <summary>
/// Runs again on a control that has its task (spec section 5, C4, "Running again"): compares what the rollout last
/// wrote with what it wants now, and changes the task through today's task-list rail by its state.
/// <list type="bullet">
/// <item>No difference: Unchanged.</item>
/// <item>Form differs and not Closed: the form is changed on the series (<c>ApplyEformChangeToSeries</c>); Changed.</item>
/// <item>Name, rhythm or group differs: NotStarted, the Danish name is renamed, <c>ChangeRepeat</c> from the task's
/// own start date, or <c>UpdateTask</c> with the new group; Running or Paused, the change is put in PendingChange for
/// "Anvend" (Task 10) and the task is untouched; Changed.</item>
/// <item>Planned start date differs (E2, NotStarted only): the task's start date is moved (<c>ChangeStartDate</c>)
/// and the link's PlannedStartDate written; Changed.</item>
/// <item>Closed: untouched and not counted (null).</item>
/// <item>The task was deleted outside Compliance: untouched; a re-run does not make it again ("Opret igen" does).</item>
/// </list>
/// </summary>
internal sealed class ControlChangeApplier(
    BackendConfigurationPnDbContext dbContext,
    IBackendConfigurationTaskListService taskListService,
    IBackendConfigurationTaskWizardService taskWizardService,
    IControlTaskUpdateModelSource updateModelSource,
    IBackendConfigurationCalendarService calendarService,
    IEFormCoreService coreHelper)
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>
    /// Changed or Unchanged, as the run counts it; null for a Closed control with a difference, which is not
    /// counted. Throws <see cref="ControlChangeRefusedException"/> when the rail refuses a step; the steps done
    /// before it are written on the link first, so the next run does not do them again. A control a run left out
    /// ("Udeladt") that is wanted again is Changed: its LastChange no longer says LeftOut.
    /// </summary>
    internal async Task<ControlChange?> ApplyAsync(ControlTaskLink link, DesiredControl desired, int runId,
        CancellationToken ct)
    {
        var difference = ControlDiff.Compare(link, desired);
        if (link.State == ControlState.Closed)
        {
            return difference == ControlDifference.None ? ControlChange.Unchanged : null;
        }

        var task = await dbContext.AreaRulePlannings.AsNoTracking()
            .Where(x => x.Id == link.AreaRulePlanningId && x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.StartDate })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (task == null)
        {
            // Deleted outside Compliance: the link remembers, "Opret igen" makes it again.
            return ControlChange.Unchanged;
        }

        var running = link.State is ControlState.Running or ControlState.Paused;
        var waiting = difference & ControlDiff.WaitsForApply;
        var pending = await PendingChangeAsync(link, desired, running, waiting, ct).ConfigureAwait(false);
        var backInScope = link.LastChange == ControlChange.LeftOut;
        if ((difference & ~ControlDiff.WaitsForApply) == ControlDifference.None
            && (running || waiting == ControlDifference.None)
            && pending == link.PendingChange
            && !backInScope)
        {
            // Nothing to do now, and any waiting change is already the one on the link.
            return ControlChange.Unchanged;
        }

        var written = new Written(link);
        try
        {
            if (!running && difference.HasFlag(ControlDifference.Name))
            {
                await RenameAsync(task.Id, desired, ct).ConfigureAwait(false);
                written.Name = desired.DanishName;
            }

            if (difference.HasFlag(ControlDifference.Form))
            {
                Require(await taskWizardService.ApplyEformChangeToSeries(task.Id, desired.CheckListId)
                    .ConfigureAwait(false));
                written.CheckListId = desired.CheckListId;
            }

            var startDate = task.StartDate;
            if (difference.HasFlag(ControlDifference.StartDate) && desired.PlannedStartDate is { } planned)
            {
                startDate = DateTime.SpecifyKind(planned.Date, DateTimeKind.Utc);
                Require(await taskListService.ChangeStartDate(new TaskListBatchStartDateModel
                {
                    TaskIds = [task.Id], StartDate = startDate.Value
                }).ConfigureAwait(false));
                written.PlannedStartDate = startDate;
            }

            if (!running && difference.HasFlag(ControlDifference.Rhythm) && desired.Rhythm is { } rhythm)
            {
                await ChangeRepeatAsync(task.Id, startDate, rhythm).ConfigureAwait(false);
                (written.RepeatType, written.RepeatEvery) = (rhythm.RepeatType, rhythm.RepeatEvery);
            }

            if (!running && difference.HasFlag(ControlDifference.Group))
            {
                await ChangeGroupAsync(task.Id, desired.WorkerTagId).ConfigureAwait(false);
                written.WorkerTagId = desired.WorkerTagId;
            }
        }
        catch (ControlChangeRefusedException)
        {
            // After a refusal too: the steps that were done are what the rollout has now written. Any other error
            // may have left the context unusable; the run clears it and counts the control Failed.
            await WriteLinkAsync(link.Id, written, pending, runId, backInScope, ct).ConfigureAwait(false);
            throw;
        }

        await WriteLinkAsync(link.Id, written, pending, runId, backInScope, ct).ConfigureAwait(false);
        return ControlChange.Changed;
    }

    /// <summary>
    /// The PendingChange the link should carry: the waiting change of a Running or Paused control, else null. When
    /// only its text differs from the one on the link (a group renamed in the SDK), the link's own is kept.
    /// </summary>
    private async Task<string?> PendingChangeAsync(ControlTaskLink link, DesiredControl desired, bool running,
        ControlDifference waiting, CancellationToken ct)
    {
        if (!running || waiting == ControlDifference.None)
        {
            return null;
        }

        var groupNames = waiting.HasFlag(ControlDifference.Group)
            ? await GroupNamesAsync([link.WrittenWorkerTagId, desired.WorkerTagId], ct).ConfigureAwait(false)
            : null;
        var pending = PendingJson(waiting, link, desired, groupNames);
        return SamePending(pending, link.PendingChange) ? link.PendingChange : pending;
    }

    /// <summary>
    /// Two waiting changes are the same when they want the same rhythm and group; the Danish text is left out, as it
    /// holds group names that can be renamed in the SDK.
    /// </summary>
    internal static bool SamePending(string? a, string? b)
    {
        if (a == b)
        {
            return true;
        }

        if (a == null || b == null)
        {
            return false;
        }

        try
        {
            using var x = JsonDocument.Parse(a);
            using var y = JsonDocument.Parse(b);
            // A failure text or any JSON that is not an object is not a waiting change.
            if (x.RootElement.ValueKind != JsonValueKind.Object || y.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            // Each key the same, or on neither ("name" is missing from a change written before a rename waited).
            return new[] { "repeatType", "repeatEvery", "workerTagId", "name" }.All(key =>
            {
                var hasLeft = x.RootElement.TryGetProperty(key, out var left);
                var hasRight = y.RootElement.TryGetProperty(key, out var right);
                return hasLeft == hasRight && (!hasLeft || left.GetRawText() == right.GetRawText());
            });
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether applying the difference would overwrite an edit made to the task outside Compliance: the task's
    /// Danish name or its group differs from what the rollout wrote, and the rollout now wants another value too.
    /// </summary>
    internal async Task<bool> OverwritesLocalEditAsync(ControlTaskLink link, DesiredControl desired,
        int danishLanguageId, CancellationToken ct)
    {
        if (link.AreaRulePlanningId == 0 || link.State == ControlState.Closed)
        {
            return false;
        }

        var difference = ControlDiff.Compare(link, desired);

        if (difference.HasFlag(ControlDifference.Name))
        {
            var name = await dbContext.AreaRuleTranslations.AsNoTracking()
                .Where(x => x.LanguageId == danishLanguageId && x.WorkflowState != Removed
                            && x.AreaRule.AreaRulesPlannings.Any(p => p.Id == link.AreaRulePlanningId))
                .Select(x => x.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (name != null && name != link.WrittenName)
            {
                return true;
            }
        }

        if (difference.HasFlag(ControlDifference.Group))
        {
            var groups = await dbContext.AreaRulePlanningWorkerTags.AsNoTracking()
                .Where(x => x.AreaRulePlanningId == link.AreaRulePlanningId && x.WorkflowState != Removed)
                .Select(x => x.TagId).ToListAsync(ct).ConfigureAwait(false);
            if (groups.Count != 1 || groups[0] != link.WrittenWorkerTagId)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The names of worker groups (SDK tags) by id, for the Danish description of a group change.</summary>
    internal async Task<Func<int, string?>> GroupNamesAsync(IReadOnlyCollection<int> tagIds, CancellationToken ct)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var names = await sdk.Tags.AsNoTracking().Where(x => tagIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        return id => names.GetValueOrDefault(id);
    }

    /// <summary>The SDK id of Danish, the language a rollout compares names in.</summary>
    internal Task<int> DanishLanguageIdAsync(CancellationToken ct) => ControlTaskRename.DanishLanguageIdAsync(coreHelper, ct);

    /// <summary>
    /// The change waiting for "Anvend", as Task 10 reads it: the wanted rhythm, group and Danish name and the Danish
    /// text, e.g. {"repeatType":3,"repeatEvery":1,"workerTagId":7,"name":"Vandsystem","text":"Hver uge → Hver måned"}.
    /// Every key is written, changed or not: what changed is what differs from the link's Written* values.
    /// </summary>
    internal static string PendingJson(ControlDifference waiting, ControlTaskLink link, DesiredControl desired,
        Func<int, string?>? groupName = null)
    {
        var rhythm = desired.Rhythm ?? new ControlRhythm(link.WrittenRepeatType, link.WrittenRepeatEvery);
        string Json(string text) => JsonSerializer.Serialize(new
        {
            repeatType = rhythm.RepeatType,
            repeatEvery = rhythm.RepeatEvery,
            workerTagId = desired.WorkerTagId,
            name = desired.DanishName,
            text
        }, PendingJsonOptions);

        // ControlTaskLink.PendingChange is varchar(1000). The name is stored exact; the text is only shown, so it is
        // made to fit: first without the old name ("Navn: … → B"), then cut with "…".
        var lines = ControlDiff.Describe(waiting, link, desired, groupName).ToList();
        var json = Json(string.Join("; ", lines));
        if (json.Length <= PendingChangeMaxLength)
        {
            return json;
        }

        var nameLine = lines.FindIndex(x => x.StartsWith(ControlDiff.NameLinePrefix, StringComparison.Ordinal));
        if (nameLine >= 0)
        {
            lines[nameLine] = $"{ControlDiff.NameLinePrefix}{Ellipsis} → {desired.DanishName}";
        }

        var text = string.Join("; ", lines);
        while ((json = Json(text)).Length > PendingChangeMaxLength && text.Length > 1)
        {
            var keep = Math.Max(0, text.Length - (json.Length - PendingChangeMaxLength) - Ellipsis.Length);
            text = text[..keep].TrimEnd() + Ellipsis;
        }

        return json;
    }

    /// <summary>The length of <c>ControlTaskLink.PendingChange</c> (varchar).</summary>
    internal const int PendingChangeMaxLength = 1000;

    private const string Ellipsis = "…";

    private static readonly JsonSerializerOptions PendingJsonOptions =
        new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The Danish name only, the one the rollout compares (<see cref="ControlDiff"/>) and warns about
    /// (<see cref="OverwritesLocalEditAsync"/>); every other language's name and every description stay as they are.
    /// </summary>
    private async Task RenameAsync(int areaRulePlanningId, DesiredControl desired, CancellationToken ct)
    {
        Require(await ControlTaskRename.RenameDanishAsync(updateModelSource, calendarService, coreHelper,
                    areaRulePlanningId, desired.DanishName, ct).ConfigureAwait(false)
                ?? throw new ControlChangeRefusedException("Task not found"));
    }

    /// <summary>"Sæt frekvens" from the task's own start date, with no end; a monthly rule keeps the start's day.</summary>
    private async Task ChangeRepeatAsync(int areaRulePlanningId, DateTime? startDate, ControlRhythm rhythm)
    {
        var start = startDate ?? throw new ControlChangeRefusedException("Task has no start date");
        Require(await taskListService.ChangeRepeat(new TaskListBatchRepeatModel
        {
            TaskIds = [areaRulePlanningId],
            StartDate = start,
            RepeatType = rhythm.RepeatType,
            RepeatEvery = rhythm.RepeatEvery,
            DayOfMonth = rhythm.RepeatType is (int)RepeatType.Month or (int)RepeatType.Year ? start.Day : null,
            RepeatEndMode = 0
        }).ConfigureAwait(false));
    }

    private async Task ChangeGroupAsync(int areaRulePlanningId, int workerTagId)
    {
        var update = await updateModelSource.BuildUpdateModelAsync(areaRulePlanningId).ConfigureAwait(false)
                     ?? throw new ControlChangeRefusedException("Task not found");
        update.WorkerTagIds = [workerTagId];
        Require(await calendarService.UpdateTask(update).ConfigureAwait(false));
    }

    private static void Require(OperationResult result)
    {
        if (!result.Success)
        {
            throw new ControlChangeRefusedException(result.Message);
        }
    }

    /// <summary>Read again after the rail's own saves, so the link is written from its stored state.</summary>
    private async Task WriteLinkAsync(int linkId, Written written, string? pending, int runId, bool backInScope,
        CancellationToken ct)
    {
        var link = await dbContext.ControlTaskLinks.FirstAsync(x => x.Id == linkId, ct).ConfigureAwait(false);
        var before = (link.WrittenName, link.WrittenCheckListId, link.WrittenRepeatType, link.WrittenRepeatEvery,
            link.WrittenWorkerTagId, link.PendingChange, link.PlannedStartDate);
        (link.WrittenName, link.WrittenCheckListId, link.WrittenRepeatType, link.WrittenRepeatEvery,
            link.WrittenWorkerTagId, link.PlannedStartDate) = (written.Name, written.CheckListId, written.RepeatType,
            written.RepeatEvery, written.WorkerTagId, written.PlannedStartDate);
        link.PendingChange = pending;
        if (!backInScope && before == (link.WrittenName, link.WrittenCheckListId, link.WrittenRepeatType, link.WrittenRepeatEvery,
                link.WrittenWorkerTagId, link.PendingChange, link.PlannedStartDate))
        {
            return;
        }

        link.LastChange = ControlChange.Changed;
        link.LastRunId = runId;
        await link.Update(dbContext).ConfigureAwait(false);
    }

    /// <summary>What the rollout has written on the task, step by step.</summary>
    private sealed class Written(ControlTaskLink link)
    {
        public string Name { get; set; } = link.WrittenName;
        public int CheckListId { get; set; } = link.WrittenCheckListId;
        public int RepeatType { get; set; } = link.WrittenRepeatType;
        public int RepeatEvery { get; set; } = link.WrittenRepeatEvery;
        public int WorkerTagId { get; set; } = link.WrittenWorkerTagId;
        public DateTime? PlannedStartDate { get; set; } = link.PlannedStartDate;
    }
}
