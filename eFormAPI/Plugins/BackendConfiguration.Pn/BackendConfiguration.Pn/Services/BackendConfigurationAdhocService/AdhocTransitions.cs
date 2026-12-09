#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using static Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocTaskStatus;

/// <summary>Every action that the §5.2 state machine decides on.</summary>
public enum AdhocTransition
{
    CreateApp,
    CreateAppLocked,
    CreateWebNoRecipients,
    CreateWebWithRecipients,
    Dispatch,
    Redispatch,
    Reassign,
    AutoStart,
    Complete,
    Uncomplete,
    Archive,
    Restore,
    Reopen,
    Delete,
    Edit,
    MoveToFolder,
    MarkSeen,
    Comment,
    AddPhoto,
    RemovePhoto,
}

/// <summary>
/// The Adhoc state machine (spec §5.2) as one table: which action may run from which status, and the status it leads
/// to. Creates run from <see cref="AdhocTaskStatus.Unspecified"/>. A "no-op" (decision H4) is an action whose target
/// state already holds: it is allowed, changes nothing and writes no event.
/// </summary>
public static class AdhocTransitions
{
    /// <summary>How a table row picks the status after the action.</summary>
    private enum Rule
    {
        /// <summary>The row's status.</summary>
        To,

        /// <summary>The status before the action.</summary>
        Same,

        /// <summary>Restore: Done when CompletedAt is set, else New.</summary>
        DoneIfCompleted,
    }

    private static readonly Dictionary<(AdhocTransition, AdhocTaskStatus), (Rule Rule, AdhocTaskStatus To)> Table = Build();

    private static readonly HashSet<(AdhocTransition, AdhocTaskStatus)> NoOps =
    [
        (AdhocTransition.Complete, Done),
        (AdhocTransition.Uncomplete, ToDistribute),
        (AdhocTransition.Uncomplete, New),
        (AdhocTransition.Uncomplete, InProgress),
        (AdhocTransition.Archive, Archived),
    ];

    private static Dictionary<(AdhocTransition, AdhocTaskStatus), (Rule, AdhocTaskStatus)> Build()
    {
        var t = new Dictionary<(AdhocTransition, AdhocTaskStatus), (Rule, AdhocTaskStatus)>
        {
            [(AdhocTransition.CreateApp, Unspecified)] = (Rule.To, New),
            [(AdhocTransition.CreateAppLocked, Unspecified)] = (Rule.To, ToDistribute),
            [(AdhocTransition.CreateWebNoRecipients, Unspecified)] = (Rule.To, ToDistribute),
            [(AdhocTransition.CreateWebWithRecipients, Unspecified)] = (Rule.To, New),
            [(AdhocTransition.Dispatch, ToDistribute)] = (Rule.To, New),
            [(AdhocTransition.Redispatch, New)] = (Rule.To, New),
            [(AdhocTransition.Redispatch, InProgress)] = (Rule.To, InProgress),
            [(AdhocTransition.Redispatch, Done)] = (Rule.To, New),
            [(AdhocTransition.Reassign, New)] = (Rule.To, New),
            [(AdhocTransition.Reassign, InProgress)] = (Rule.To, InProgress),
            [(AdhocTransition.AutoStart, New)] = (Rule.To, InProgress),
            [(AdhocTransition.Complete, New)] = (Rule.To, Done),
            [(AdhocTransition.Complete, InProgress)] = (Rule.To, Done),
            [(AdhocTransition.Uncomplete, Done)] = (Rule.To, New),
            [(AdhocTransition.Restore, Archived)] = (Rule.DoneIfCompleted, Unspecified),
            [(AdhocTransition.Reopen, Done)] = (Rule.To, New),
            [(AdhocTransition.Reopen, Archived)] = (Rule.To, New),
        };

        foreach (var from in new[] { ToDistribute, New, InProgress, Done })
        {
            t[(AdhocTransition.Archive, from)] = (Rule.To, Archived);
            t[(AdhocTransition.Edit, from)] = (Rule.Same, from);
            t[(AdhocTransition.Comment, from)] = (Rule.Same, from);
            t[(AdhocTransition.AddPhoto, from)] = (Rule.Same, from);
            t[(AdhocTransition.RemovePhoto, from)] = (Rule.Same, from);
        }

        foreach (var from in new[] { ToDistribute, New, InProgress, Done, Archived })
        {
            t[(AdhocTransition.Delete, from)] = (Rule.Same, from);
            t[(AdhocTransition.MoveToFolder, from)] = (Rule.Same, from);
            t[(AdhocTransition.MarkSeen, from)] = (Rule.Same, from);
        }

        return t;
    }

    public static bool IsAllowed(AdhocTransition action, AdhocTaskStatus from) =>
        Table.ContainsKey((action, from)) || NoOps.Contains((action, from));

    /// <summary>True when <paramref name="action"/>'s target state already holds (H4): nothing to change, no event.</summary>
    public static bool IsNoOp(AdhocTransition action, AdhocTaskStatus from) => NoOps.Contains((action, from));

    /// <summary>Refuses <paramref name="action"/> on <paramref name="task"/>'s current status.</summary>
    /// <exception cref="AdhocPreconditionException">"invalid_transition" when the table has no row.</exception>
    public static void Require(AdhocTransition action, AdhocTaskEntity task)
    {
        if (!IsAllowed(action, EffectiveStatus(task)))
        {
            throw new AdhocPreconditionException(AdhocPreconditionException.InvalidTransition);
        }
    }

    /// <summary>The status after <paramref name="action"/>.</summary>
    /// <exception cref="AdhocPreconditionException">"invalid_transition" when the table has no row.</exception>
    public static AdhocTaskStatus Next(AdhocTransition action, AdhocTaskStatus from, bool hasCompletedAt)
    {
        if (NoOps.Contains((action, from)))
        {
            return from;
        }

        if (!Table.TryGetValue((action, from), out var row))
        {
            throw new AdhocPreconditionException(AdhocPreconditionException.InvalidTransition);
        }

        return row.Rule switch
        {
            Rule.Same => from,
            Rule.DoneIfCompleted => hasCompletedAt ? Done : New,
            _ => row.To,
        };
    }

    /// <summary>
    /// The row's status. A row an old build wrote between the base bump and S3 can carry Completed/Archived with
    /// Status still at New (or 0); the legacy flags win then, until <c>admin/resync-status</c> has fixed the row.
    /// </summary>
    public static AdhocTaskStatus EffectiveStatus(AdhocTaskEntity task) =>
        task.Status == Unspecified || (task.Status == New && (task.Completed || task.Archived))
            ? AdhocTaskStatuses.FromLegacyFlags(task.Completed, task.Archived)
            : task.Status;

    /// <summary>Writes <paramref name="status"/> and the legacy Completed/Archived flags old clients read (§5.3).</summary>
    public static void ApplyStatus(AdhocTaskEntity task, AdhocTaskStatus status)
    {
        ArgumentNullException.ThrowIfNull(task);
        task.Status = status;
        task.Completed = AdhocTaskStatuses.CompletedFlag(status, task.CompletedAt);
        task.Archived = AdhocTaskStatuses.ArchivedFlag(status);
    }
}
