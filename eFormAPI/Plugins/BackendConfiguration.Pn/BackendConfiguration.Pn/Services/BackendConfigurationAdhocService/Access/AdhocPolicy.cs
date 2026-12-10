#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// The §6.3 permission matrix: the one place that decides whether an actor may do something to a task. Angular and
/// Flutter only mirror it. "Leader" means a role of Leader or higher on the task's property (Owner and Web Adhoc users
/// have it everywhere).
/// </summary>
public static class AdhocPolicy
{
    private const int ExecutionRuleEveryone = 1;

    /// <summary>
    /// A worker row created by one of the actor's sites, or a user row created by the actor's login. Legacy web rows
    /// (CreatedByWorkerId 0, kind Worker) have no creator: no actor owns site 0.
    /// </summary>
    public static bool IsCreator(AdhocAccess access, AdhocTaskFacts task) => task.CreatedByKind switch
    {
        AdhocActorKind.Worker => task.CreatedByWorkerId > 0 && access.IsOwnSite(task.CreatedByWorkerId),
        AdhocActorKind.User => task.CreatedByEformUserId != null && task.CreatedByEformUserId == access.Actor.UserId,
        _ => false,
    };

    /// <summary>One of the actor's sites is a recipient, or the task is for everyone and the actor works on the property.</summary>
    public static bool IsRecipient(AdhocAccess access, AdhocTaskFacts task) =>
        task.RecipientSiteIds.Overlaps(access.Actor.SiteIds)
        || (task.ExecutionRule == ExecutionRuleEveryone && access.RoleOn(task.PropertyId) >= AdhocRole.Employee);

    /// <param name="task">Null for operations that are not about a task (Create, rules, labels, folders).</param>
    /// <param name="propertyId">Required for <see cref="AdhocOperation.Create"/>; otherwise the task's property is used.</param>
    public static bool Allows(AdhocOperation op, AdhocAccess access, AdhocTaskFacts? task, int? propertyId = null)
    {
        switch (op)
        {
            case AdhocOperation.Create:
                var target = propertyId ?? task?.PropertyId
                    ?? throw new ArgumentException("Create needs a property.", nameof(propertyId));
                return access.RoleOn(target) >= AdhocRole.Employee;
            case AdhocOperation.ReadRules:
                return access.HasAnyRole;
            case AdhocOperation.WriteRules:
            case AdhocOperation.ManageLabels:
            case AdhocOperation.ReadKpis:
                return access.IsLeaderAnywhere;
            case AdhocOperation.ManageFolders:
                return task == null ? access.IsLeaderAnywhere : access.IsLeaderOn(task.PropertyId);
        }

        if (task == null)
        {
            throw new ArgumentException($"{op} needs a task.", nameof(task));
        }

        var leader = access.IsLeaderOn(task.PropertyId);
        var creator = IsCreator(access, task);
        var recipient = IsRecipient(access, task);

        // App channel (F5): every action on a task also needs a role on its property. A worker taken off the
        // property loses the task from its list and every action on it - creator rights (Edit, Archive, Delete)
        // included, as UpdateTask's property check already did before M6. The web is unchanged.
        if (access.Actor.Channel == AdhocChannel.App
            && op is AdhocOperation.Complete or AdhocOperation.Uncomplete or AdhocOperation.Comment
                or AdhocOperation.AddPhoto or AdhocOperation.RemovePhoto or AdhocOperation.Reassign
                or AdhocOperation.Edit or AdhocOperation.Archive or AdhocOperation.Delete
            && access.RoleOn(task.PropertyId) < AdhocRole.Employee)
        {
            return false;
        }

        return op switch
        {
            AdhocOperation.See => Sees(access, task, leader, creator, recipient),
            AdhocOperation.Edit or AdhocOperation.Archive or AdhocOperation.Delete => leader || creator,
            AdhocOperation.Restore or AdhocOperation.Dispatch => leader,
            AdhocOperation.Reassign or AdhocOperation.Complete or AdhocOperation.Comment or AdhocOperation.AddPhoto =>
                leader || creator || recipient,
            AdhocOperation.Uncomplete => leader || creator
                                         || IsOwn(access, task.CompletedByWorkerId, task.CompletedByUserId),
            AdhocOperation.RemovePhoto => leader || creator
                                          || IsOwn(access, task.PhotoUploadedByWorkerId, task.PhotoUploadedByUserId),
            AdhocOperation.MarkSeen => access.Actor.SiteIds.Count > 0 && Sees(access, task, leader, creator, recipient),
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, null),
        };
    }

    /// <summary><see cref="Allows"/>, throwing <see cref="AdhocTaskUnauthorizedException"/> when refused.</summary>
    public static void Require(AdhocOperation op, AdhocAccess access, AdhocTaskFacts? task, int? propertyId = null)
    {
        if (!Allows(op, access, task, propertyId))
        {
            var target = task != null ? $"adhoc task {task.TaskId}" : $"property {propertyId?.ToString() ?? "-"}";
            throw new AdhocTaskUnauthorizedException($"{Describe(access.Actor)} may not {op} on {target}.");
        }
    }

    /// <summary>
    /// Web: leader, creator or recipient. App (decision F5): the employee rule only, so a leader's phone shows what it
    /// showed before M6; the creator/recipient must still work on the property.
    /// </summary>
    private static bool Sees(AdhocAccess access, AdhocTaskFacts task, bool leader, bool creator, bool recipient) =>
        access.Actor.Channel == AdhocChannel.App
            ? (creator || recipient) && access.RoleOn(task.PropertyId) >= AdhocRole.Employee
            : leader || creator || recipient;

    private static bool IsOwn(AdhocAccess access, int? siteId, int? userId) =>
        (siteId is > 0 && access.IsOwnSite(siteId.Value))
        || (userId != null && userId == access.Actor.UserId);

    private static string Describe(AdhocActor actor) => actor.Kind switch
    {
        AdhocActorKind.Worker => $"Worker {actor.PrimarySiteId}",
        AdhocActorKind.User => $"User {actor.UserId}",
        _ => "System",
    };
}
