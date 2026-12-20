#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>
/// A link with no task id (spec section 5, "A crash between steps 1 and 5"). The task may exist without the link
/// pointing at it, so the next run looks for live <c>CreatedInGuide</c> tasks on the property with the template's
/// form, made after the link, that no link points at. One made within ten minutes after the link is adopted; one
/// made later may be a customer's own and is left alone; none is made on the same link; more are reported with
/// their ids and nothing is guessed. Only rollouts make tasks with a template's form, so a match is
/// ours.
/// </summary>
internal sealed class ControlOrphanAdopter(
    BackendConfigurationPnDbContext dbContext,
    ControlTaskCreator creator,
    ControlTaskWriter writer)
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>A younger link may still be in the making by another request.</summary>
    internal static readonly TimeSpan MinimumAge = TimeSpan.FromMinutes(10);

    /// <summary>"Flere mulige opgaver: 12, 13", in PendingChange.</summary>
    internal static string SeveralCandidates(string ids) => $"Flere mulige opgaver: {ids}";

    /// <summary>
    /// A link with no task is taken once it is ten minutes old (since its last write), or at once when the creator
    /// recorded a failure on it (PendingChange set): such a create is over and no other request is making it.
    /// </summary>
    internal static bool IsDue(ControlTaskLink link, DateTime utcNow) =>
        link.AreaRulePlanningId == 0
        && (link.PendingChange != null || utcNow - (link.UpdatedAt ?? link.CreatedAt) >= MinimumAge);

    /// <summary>A task a crash may have left without its link.</summary>
    internal sealed record Orphan(int Id, int ItemPlanningId, DateTime? StartDate, int? RepeatType, int EformId,
        DateTime CreatedAt);

    /// <summary>
    /// Whether the crashed create of <paramref name="link"/> could have made <paramref name="orphan"/>: within
    /// <see cref="MinimumAge"/> after the link. Only such a task may be adopted, or deleted with a left-out link; a
    /// later one may have been made by hand and is never touched.
    /// </summary>
    internal static bool MadeByTheCrashedCreate(ControlTaskLink link, Orphan orphan) =>
        orphan.CreatedAt <= link.CreatedAt + MinimumAge;

    /// <summary>"Opgaven slettes ikke, den kan være oprettet i hånden: 12", in PendingChange.</summary>
    internal static string NotDeletedMaybeHandMade(string ids) =>
        $"Opgaven slettes ikke, den kan være oprettet i hånden: {ids}";

    /// <summary>"Opgaven overtages ikke, den kan være oprettet i hånden: 12", in PendingChange.</summary>
    internal static string NotAdoptedMaybeHandMade(string ids) =>
        $"Opgaven overtages ikke, den kan være oprettet i hånden: {ids}";

    /// <summary>
    /// Live <c>CreatedInGuide</c> tasks on the link's property with one of the forms, made at or after the link, that
    /// no link points at; by id.
    /// </summary>
    internal async Task<List<Orphan>> OrphansAsync(ControlTaskLink link, int[] forms, CancellationToken ct) =>
        await dbContext.AreaRulePlannings.AsNoTracking()
            .Where(x => x.PropertyId == link.PropertyId && x.WorkflowState != Removed
                        && x.AreaRule.WorkflowState != Removed && x.AreaRule.CreatedInGuide
                        && x.AreaRule.EformId != null && forms.Contains(x.AreaRule.EformId.Value)
                        && x.CreatedAt >= link.CreatedAt
                        && !dbContext.ControlTaskLinks.Any(l => l.AreaRulePlanningId == x.Id))
            .OrderBy(x => x.Id)
            .Select(x => new Orphan(x.Id, x.ItemPlanningId, x.StartDate, x.RepeatType, x.AreaRule.EformId!.Value,
                x.CreatedAt))
            .ToListAsync(ct).ConfigureAwait(false);

    /// <summary>
    /// Returns the link as it ends: with a task id when one was adopted or made, otherwise with AreaRulePlanningId 0
    /// and the reason in PendingChange.
    /// </summary>
    internal async Task<ControlTaskLink> ResolveAsync(ControlTaskLink zeroLink, DesiredControl desired, int runId,
        CancellationToken ct)
    {
        var link = await dbContext.ControlTaskLinks.FirstAsync(x => x.Id == zeroLink.Id, ct).ConfigureAwait(false);
        if (link.AreaRulePlanningId != 0)
        {
            return link;
        }

        var rollout = await dbContext.ControlRollouts.AsNoTracking()
            .FirstAsync(x => x.Id == link.ControlRolloutId, ct).ConfigureAwait(false);
        var candidates = await OrphansAsync(link, [link.WrittenCheckListId, desired.CheckListId], ct)
            .ConfigureAwait(false);

        switch (candidates.Count)
        {
            case 0:
                return await creator.CreateTaskAsync(rollout, desired, link, runId, ct).ConfigureAwait(false);
            case 1 when MadeByTheCrashedCreate(link, candidates[0]):
                return await AdoptAsync(link, candidates[0], rollout, runId, ct).ConfigureAwait(false);
            case 1:
                // Made later than the crashed create could have: neither adopted nor deleted, and no twin made.
                return await RefuseAsync(link, NotAdoptedMaybeHandMade(candidates[0].Id.ToString()), runId)
                    .ConfigureAwait(false);
            default:
                return await RefuseAsync(link, SeveralCandidates(string.Join(", ", candidates.Select(x => x.Id))),
                    runId).ConfigureAwait(false);
        }
    }

    /// <summary>The link keeps no task, with the reason in PendingChange; LastChange stays.</summary>
    private async Task<ControlTaskLink> RefuseAsync(ControlTaskLink link, string reason, int runId)
    {
        link.PendingChange = reason;
        link.LastRunId = runId;
        await link.Update(dbContext).ConfigureAwait(false);
        return link;
    }

    /// <summary>The one orphan becomes the link's task; the crash may have come before its calendar rows.</summary>
    private async Task<ControlTaskLink> AdoptAsync(ControlTaskLink link, Orphan orphan, ControlRollout rollout,
        int runId, CancellationToken ct)
    {
        var hasCalendarRows =
            await dbContext.CalendarConfigurations.AnyAsync(x => x.AreaRulePlanningId == orphan.Id
                && x.WorkflowState != Removed, ct).ConfigureAwait(false)
            && await dbContext.AreaRulePlanningWorkerTags.AnyAsync(x => x.AreaRulePlanningId == orphan.Id
                && x.WorkflowState != Removed, ct).ConfigureAwait(false);
        if (!hasCalendarRows)
        {
            await writer.WriteAsync(orphan.Id,
                DateTime.SpecifyKind((orphan.StartDate ?? rollout.DefaultStartDate).Date, DateTimeKind.Utc),
                orphan.RepeatType ?? link.WrittenRepeatType, rollout.StartHour, rollout.Duration,
                link.WrittenWorkerTagId, ct).ConfigureAwait(false);
        }

        link.AreaRulePlanningId = orphan.Id;
        link.ItemPlanningId = orphan.ItemPlanningId;
        // The form the task really has, so the next run does not change it to the form it already has.
        link.WrittenCheckListId = orphan.EformId;
        link.PendingChange = null;
        link.LastChange = ControlChange.New;
        link.LastRunId = runId;
        await link.Update(dbContext).ConfigureAwait(false);
        return link;
    }
}
