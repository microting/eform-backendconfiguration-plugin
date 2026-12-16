using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Planning = Microting.ItemsPlanningBase.Infrastructure.Data.Entities.Planning;

namespace BackendConfiguration.Pn.Services.FieldFrequency;

#nullable enable

/// <summary>A past round of a task with frequencies: its pattern date, the day it is shown on, and its row if any.</summary>
internal sealed record PastRound(DateTime OriginalDate, DateTime Shown, Compliance? Row);

/// <summary>
/// What the services that create rounds (the event deploy, the catch-up and the past-series backfill) share for a
/// task with frequencies.
/// </summary>
internal static class FrequencyRounds
{
    /// <summary>
    /// The eForm a task's rounds are deployed from: the AreaRule's when it is loaded and set, otherwise the
    /// planning's RelatedEFormId. <paramref name="planning"/> is a live planning (WorkflowState not Removed), or
    /// null; then the result is 0.
    /// </summary>
    internal static int EformIdOf(AreaRulePlanning arp, Planning? planning) =>
        arp.AreaRule?.EformId is { } areaRuleEformId && areaRuleEformId > 0
            ? areaRuleEformId
            : planning?.RelatedEFormId ?? 0;

    /// <summary><see cref="EformIdOf"/> for a caller that has not loaded the planning; read only when needed.</summary>
    internal static async Task<int> EformIdOfAsync(
        AreaRulePlanning arp, ItemsPlanningPnDbContext itemsPlanningPnDbContext, CancellationToken ct) =>
        arp.AreaRule?.EformId is { } areaRuleEformId && areaRuleEformId > 0
            ? areaRuleEformId
            : await itemsPlanningPnDbContext.Plannings.AsNoTracking()
                .Where(p => p.Id == arp.ItemPlanningId && p.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(p => p.RelatedEFormId)
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);

    /// <summary>
    /// The day each moved round is shown on, by its original date: the live, not deleted moves of the
    /// AreaRulePlanning. The latest move of a date wins.
    /// </summary>
    internal static async Task<Dictionary<DateTime, DateTime>> ShownDatesOfMovedRoundsAsync(
        BackendConfigurationPnDbContext context, int areaRulePlanningId, CancellationToken ct)
    {
        var moves = await context.CalendarOccurrenceExceptions.AsNoTracking()
            .Where(x => x.AreaRulePlanningId == areaRulePlanningId
                        && x.WorkflowState != Constants.WorkflowStates.Removed
                        && !x.IsDeleted
                        && x.NewDate != null)
            .Select(x => new { x.Id, x.OriginalDate, NewDate = x.NewDate!.Value })
            .ToListAsync(ct).ConfigureAwait(false);
        return moves
            .Where(x => x.NewDate.Date != x.OriginalDate.Date)
            .GroupBy(x => x.OriginalDate.Date)
            .ToDictionary(g => g.Key, g => g.MaxBy(x => x.Id)!.NewDate.Date);
    }

    /// <summary>
    /// Each pattern date with the day it is shown on and its row (untracked, any state), read once for the whole
    /// series: the moves once and the rows by <see cref="IRoundFieldsService.FindRows"/>, the same rule as
    /// <see cref="IRoundFieldsService.FindRow"/>.
    /// </summary>
    internal static async Task<List<PastRound>> PastRoundsAsync(
        IRoundFieldsService roundFieldsService,
        BackendConfigurationPnDbContext context,
        AreaRulePlanning arp,
        int eformId,
        IReadOnlyCollection<DateTime> originalDates,
        CancellationToken ct)
    {
        var shownDates = await ShownDatesOfMovedRoundsAsync(context, arp.Id, ct).ConfigureAwait(false);
        var rows = await roundFieldsService.FindRows(arp, eformId, originalDates, ct).ConfigureAwait(false);
        return originalDates.Select(d => d.Date).Distinct()
            .Select(d => new PastRound(d, shownDates.GetValueOrDefault(d, d), rows.GetValueOrDefault(d)))
            .ToList();
    }

    /// <summary>
    /// Gives a round's row its original date and, when <paramref name="deadline"/> is given, that Deadline, on a
    /// tracked copy, with its version. Each caller keeps its own guard on which rows it may write. True only when
    /// the row and its version are both saved. The database holds one row per task and Deadline, so a concurrent
    /// write can make this fail: that is logged as an error, the row is put back as it was (the base Update saves
    /// the row first and its version in a second save, so the row may already be saved), every entry the write
    /// added or changed is detached so later writes of the same context are not poisoned, and false is returned.
    /// </summary>
    internal static async Task<bool> SetRoundDatesAsync(
        BackendConfigurationPnDbContext context,
        int rowId,
        DateTime originalDate,
        DateTime? deadline,
        ILogger logger,
        CancellationToken ct)
    {
        var row = await context.Compliances.FirstAsync(c => c.Id == rowId, ct).ConfigureAwait(false);
        var original = Midnight(originalDate);
        if (row.OriginalDate == original && (deadline == null || row.Deadline == Midnight(deadline.Value)))
        {
            return true;
        }

        var before = (row.Deadline, row.OriginalDate, row.Version, row.UpdatedAt);
        row.OriginalDate = original;
        if (deadline != null)
        {
            row.Deadline = Midnight(deadline.Value);
        }

        try
        {
            await row.Update(context).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException e)
        {
            logger.LogError(e,
                "Could not give compliance {ComplianceId} of planning {PlanningId} the original date {OriginalDate} and Deadline {Deadline}; it is left as it was",
                row.Id, row.PlanningId, original.ToString("yyyy-MM-dd"),
                (deadline ?? row.Deadline).ToString("yyyy-MM-dd"));
            foreach (var entry in context.ChangeTracker.Entries()
                         .Where(x => (x.Entity == row || x.Entity is ComplianceVersion { ComplianceId: var id } && id == rowId)
                                     && x.State != EntityState.Detached)
                         .ToList())
            {
                entry.State = EntityState.Detached;
            }

            await PutBackAsync(context, rowId, before, logger, ct).ConfigureAwait(false);
            return false;
        }
    }

    /// <summary>When the row was saved and only its version failed, the row gets its old values back.</summary>
    private static async Task PutBackAsync(
        BackendConfigurationPnDbContext context,
        int rowId,
        (DateTime Deadline, DateTime? OriginalDate, int Version, DateTime? UpdatedAt) before,
        ILogger logger,
        CancellationToken ct)
    {
        try
        {
            await context.Compliances
                .Where(c => c.Id == rowId && c.Version != before.Version)
                .ExecuteUpdateAsync(x => x
                    .SetProperty(c => c.Deadline, before.Deadline)
                    .SetProperty(c => c.OriginalDate, before.OriginalDate)
                    .SetProperty(c => c.Version, before.Version)
                    .SetProperty(c => c.UpdatedAt, before.UpdatedAt), ct)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(e, "Could not put compliance {ComplianceId} back as it was", rowId);
        }
    }

    private static DateTime Midnight(DateTime day) => new(day.Year, day.Month, day.Day, 0, 0, 0);
}
