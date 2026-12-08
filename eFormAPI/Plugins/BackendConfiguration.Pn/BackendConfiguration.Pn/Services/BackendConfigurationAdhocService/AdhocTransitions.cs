#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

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
    private const AdhocTaskStatus None = AdhocTaskStatus.Unspecified;
    private const AdhocTaskStatus Fordel = AdhocTaskStatus.ToDistribute;
    private const AdhocTaskStatus Ny = AdhocTaskStatus.New;
    private const AdhocTaskStatus Igang = AdhocTaskStatus.InProgress;
    private const AdhocTaskStatus Udf = AdhocTaskStatus.Done;
    private const AdhocTaskStatus Ark = AdhocTaskStatus.Archived;

    /// <summary>Marks "same status as before" in the table.</summary>
    private const AdhocTaskStatus Same = (AdhocTaskStatus)(-1);

    /// <summary>Marks Restore's "Done when CompletedAt is set, else New".</summary>
    private const AdhocTaskStatus DoneIfCompleted = (AdhocTaskStatus)(-2);

    private static readonly AdhocTaskStatus[] Live = [Fordel, Ny, Igang, Udf, Ark];
    private static readonly AdhocTaskStatus[] NotArchived = [Fordel, Ny, Igang, Udf];

    private static readonly Dictionary<(AdhocTransition, AdhocTaskStatus), AdhocTaskStatus> Table = Build();

    private static readonly HashSet<(AdhocTransition, AdhocTaskStatus)> NoOps =
    [
        (AdhocTransition.Complete, Udf),
        (AdhocTransition.Uncomplete, Fordel),
        (AdhocTransition.Uncomplete, Ny),
        (AdhocTransition.Uncomplete, Igang),
        (AdhocTransition.Archive, Ark),
    ];

    private static Dictionary<(AdhocTransition, AdhocTaskStatus), AdhocTaskStatus> Build()
    {
        var t = new Dictionary<(AdhocTransition, AdhocTaskStatus), AdhocTaskStatus>
        {
            [(AdhocTransition.CreateApp, None)] = Ny,
            [(AdhocTransition.CreateAppLocked, None)] = Fordel,
            [(AdhocTransition.CreateWebNoRecipients, None)] = Fordel,
            [(AdhocTransition.CreateWebWithRecipients, None)] = Ny,
            [(AdhocTransition.Dispatch, Fordel)] = Ny,
            [(AdhocTransition.Redispatch, Ny)] = Ny,
            [(AdhocTransition.Redispatch, Igang)] = Igang,
            [(AdhocTransition.Redispatch, Udf)] = Ny,
            [(AdhocTransition.Reassign, Ny)] = Ny,
            [(AdhocTransition.Reassign, Igang)] = Igang,
            [(AdhocTransition.AutoStart, Ny)] = Igang,
            [(AdhocTransition.Complete, Ny)] = Udf,
            [(AdhocTransition.Complete, Igang)] = Udf,
            [(AdhocTransition.Uncomplete, Udf)] = Ny,
            [(AdhocTransition.Restore, Ark)] = DoneIfCompleted,
            [(AdhocTransition.Reopen, Udf)] = Ny,
            [(AdhocTransition.Reopen, Ark)] = Ny,
        };

        foreach (var from in NotArchived)
        {
            t[(AdhocTransition.Archive, from)] = Ark;
            t[(AdhocTransition.Edit, from)] = Same;
            t[(AdhocTransition.Comment, from)] = Same;
            t[(AdhocTransition.AddPhoto, from)] = Same;
            t[(AdhocTransition.RemovePhoto, from)] = Same;
        }

        foreach (var from in Live)
        {
            t[(AdhocTransition.Delete, from)] = Same;
            t[(AdhocTransition.MoveToFolder, from)] = Same;
            t[(AdhocTransition.MarkSeen, from)] = Same;
        }

        return t;
    }

    public static bool IsAllowed(AdhocTransition action, AdhocTaskStatus from) =>
        Table.ContainsKey((action, from)) || NoOps.Contains((action, from));

    /// <summary>True when <paramref name="action"/>'s target state already holds (H4): nothing to change, no event.</summary>
    public static bool IsNoOp(AdhocTransition action, AdhocTaskStatus from) => NoOps.Contains((action, from));

    /// <summary>The status after <paramref name="action"/>.</summary>
    /// <exception cref="AdhocPreconditionException">"invalid_transition" when the table has no row.</exception>
    public static AdhocTaskStatus Next(AdhocTransition action, AdhocTaskStatus from, bool hasCompletedAt)
    {
        if (NoOps.Contains((action, from)))
        {
            return from;
        }

        if (!Table.TryGetValue((action, from), out var to))
        {
            throw new AdhocPreconditionException(AdhocPreconditionException.InvalidTransition);
        }

        return to switch
        {
            Same => from,
            DoneIfCompleted => hasCompletedAt ? Udf : Ny,
            _ => to,
        };
    }

    /// <summary>Writes <paramref name="status"/> and the legacy Completed/Archived flags old clients read (§5.3).</summary>
    public static void ApplyStatus(AdhocTaskEntity task, AdhocTaskStatus status)
    {
        ArgumentNullException.ThrowIfNull(task);
        task.Status = status;
        task.Completed = AdhocTaskStatuses.CompletedFlag(status, task.CompletedAt);
        task.Archived = AdhocTaskStatuses.ArchivedFlag(status);
    }
}
