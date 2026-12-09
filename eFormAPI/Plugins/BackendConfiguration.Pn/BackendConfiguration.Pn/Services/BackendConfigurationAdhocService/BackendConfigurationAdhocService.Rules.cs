#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Access;
using Infrastructure.Models.Adhoc;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Rules;

/// <summary>
/// "Medarbejdere sender kun opgaver ind" on the write paths (spec §9.3, decisions J2/J3): what a locked caller may not
/// set is stripped and recorded in a RuleApplied event, never refused - an old app would park a refused row for good.
/// </summary>
public partial class BackendConfigurationAdhocService
{
    public async Task<AdhocCreatePolicyModel> GetCreatePolicy(AdhocActor actor, int propertyId)
    {
        var access = await accessResolver.ResolveAsync(actor);
        AdhocPolicy.Require(AdhocOperation.Create, access, null, propertyId);
        var locked = await rules.IsLockedAsync(access, propertyId);
        return new AdhocCreatePolicyModel
        {
            Locked = locked,
            IsLeader = access.IsLeaderOn(propertyId),
            Reason = locked ? AdhocRuleKeys.SubmitOnly : "",
        };
    }

    // The RuleApplied payload names (§4.4), in the order they are listed.
    private const string StrippedAssignees = "assignees";
    private const string StrippedGroups = "groups";
    private const string StrippedDeadline = "deadline";
    private const string StrippedExecutionRule = "executionRule";

    /// <summary>J2, create: anything the request sets that a submission may not carry.</summary>
    private static List<string> StrippedOnCreate(AdhocTaskCreateModel model) => Names(
        (model.AssignedWorkerIds is { Count: > 0 }, StrippedAssignees),
        (model.GroupIds is { Count: > 0 }, StrippedGroups),
        (model.Deadline != null || model.DeadlineDate != null || model.DeadlineTimeMinutes != null, StrippedDeadline),
        (model.ExecutionRule == (int)AdhocExecutionRuleValue.Everyone, StrippedExecutionRule));

    /// <summary>J2, copy: what the source carries that a submission may not (group assignments are never copied).</summary>
    private static List<string> StrippedOnCopy(List<int> sourceSiteIds, DeadlineColumns sourceDeadline,
        int sourceExecutionRule) => Names(
        (sourceSiteIds.Count > 0, StrippedAssignees),
        (sourceDeadline.Date != null || sourceDeadline.Deadline != null, StrippedDeadline),
        (sourceExecutionRule == (int)AdhocExecutionRuleValue.Everyone, StrippedExecutionRule));

    /// <summary>
    /// J2, update: a field counts only when the request differs from what is stored, so an old app echoing the whole
    /// model strips nothing. Returns the names and a copy of the request with the stored assignees and execution rule
    /// put back (the caller keeps the stored deadline when "deadline" is listed). Groups are never changed by an
    /// update (J4), so they are never stripped here.
    /// </summary>
    private async Task<(List<string> Stripped, AdhocTaskCreateModel Edit)> StripLockedUpdateAsync(
        AdhocTaskEntity task, AdhocTaskCreateModel model, DeadlineColumns stored, DeadlineColumns resolved)
    {
        var assigneesSent = !model.SkipAssigneeReconcile && model.AssignedWorkerIds != null;
        var assigneesChanged = assigneesSent
                               && !(await LoadAssignedWorkerIdsAsync(task.Id)).ToHashSet()
                                   .SetEquals(model.AssignedWorkerIds!);
        var stripped = Names(
            (assigneesChanged, StrippedAssignees),
            (resolved.MovesFrom(stored), StrippedDeadline),
            (model.ExecutionRule != task.ExecutionRule, StrippedExecutionRule));

        var edit = JsonSerializer.Deserialize<AdhocTaskCreateModel>(JsonSerializer.Serialize(model))!;
        edit.AssignedWorkerIds = null;
        edit.ExecutionRule = task.ExecutionRule;
        return (stripped, edit);
    }

    /// <summary>RuleApplied {stripped:[...]} next to the action's own event; nothing when nothing was stripped.</summary>
    private async Task AppendRuleAppliedAsync(AdhocAccess access, AdhocTaskEntity task, List<string> stripped)
    {
        if (stripped.Count > 0)
        {
            await AdhocEvents.AppendAsync(dbContext, access, task.Id, task.PropertyId, AdhocEventType.RuleApplied,
                new { stripped });
        }
    }

    private static List<string> Names(params (bool Stripped, string Name)[] fields) =>
        fields.Where(f => f.Stripped).Select(f => f.Name).ToList();
}
