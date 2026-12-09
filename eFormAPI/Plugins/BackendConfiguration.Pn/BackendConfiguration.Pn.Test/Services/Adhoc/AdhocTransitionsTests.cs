#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services.Adhoc;

/// <summary>
/// The §5.2 transition table, every (action, from) pair: the expected rows are written out here independently of
/// <see cref="AdhocTransitions"/>, and every pair not listed must be refused with "invalid_transition".
/// </summary>
[TestFixture]
public class AdhocTransitionsTests
{
    private const AdhocTaskStatus None = AdhocTaskStatus.Unspecified;
    private const AdhocTaskStatus Fordel = AdhocTaskStatus.ToDistribute;
    private const AdhocTaskStatus Ny = AdhocTaskStatus.New;
    private const AdhocTaskStatus Igang = AdhocTaskStatus.InProgress;
    private const AdhocTaskStatus Udf = AdhocTaskStatus.Done;
    private const AdhocTaskStatus Ark = AdhocTaskStatus.Archived;

    /// <summary>The allowed rows; hasCompletedAt = false (Restore's true case is its own test).</summary>
    private static Dictionary<(AdhocTransition, AdhocTaskStatus), AdhocTaskStatus> Expected()
    {
        var e = new Dictionary<(AdhocTransition, AdhocTaskStatus), AdhocTaskStatus>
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
            [(AdhocTransition.Complete, Udf)] = Udf, // no-op
            [(AdhocTransition.Uncomplete, Udf)] = Ny,
            [(AdhocTransition.Uncomplete, Fordel)] = Fordel, // no-op
            [(AdhocTransition.Uncomplete, Ny)] = Ny, // no-op
            [(AdhocTransition.Uncomplete, Igang)] = Igang, // no-op
            [(AdhocTransition.Archive, Ark)] = Ark, // no-op
            [(AdhocTransition.Restore, Ark)] = Ny,
            [(AdhocTransition.Reopen, Udf)] = Ny,
            [(AdhocTransition.Reopen, Ark)] = Ny,
        };
        foreach (var from in new[] { Fordel, Ny, Igang, Udf })
        {
            e[(AdhocTransition.Archive, from)] = Ark;
            e[(AdhocTransition.Edit, from)] = from;
            e[(AdhocTransition.Comment, from)] = from;
            e[(AdhocTransition.AddPhoto, from)] = from;
            e[(AdhocTransition.RemovePhoto, from)] = from;
        }

        foreach (var from in new[] { Fordel, Ny, Igang, Udf, Ark })
        {
            e[(AdhocTransition.Delete, from)] = from;
            e[(AdhocTransition.MoveToFolder, from)] = from;
            e[(AdhocTransition.MarkSeen, from)] = from;
        }

        return e;
    }

    private static IEnumerable<TestCaseData> AllPairs()
    {
        var expected = Expected();
        foreach (var action in Enum.GetValues<AdhocTransition>())
        {
            foreach (var from in Enum.GetValues<AdhocTaskStatus>())
            {
                AdhocTaskStatus? to = expected.TryGetValue((action, from), out var t) ? t : null;
                yield return new TestCaseData(action, from, to).SetName($"EveryRow_{action}_{from}");
            }
        }
    }

    [TestCaseSource(nameof(AllPairs))]
    public void EveryRow(AdhocTransition action, AdhocTaskStatus from, AdhocTaskStatus? expected)
    {
        if (expected == null)
        {
            Assert.That(AdhocTransitions.IsAllowed(action, from), Is.False);
            var ex = Assert.Throws<AdhocPreconditionException>(() => AdhocTransitions.Next(action, from, false));
            Assert.That(ex!.Reason, Is.EqualTo("invalid_transition"));
            return;
        }

        Assert.That(AdhocTransitions.IsAllowed(action, from), Is.True);
        Assert.That(AdhocTransitions.Next(action, from, false), Is.EqualTo(expected.Value));
    }

    [Test]
    public void Restore_WithCompletedAt_IsDone()
    {
        Assert.That(AdhocTransitions.Next(AdhocTransition.Restore, Ark, true), Is.EqualTo(Udf));
        Assert.That(AdhocTransitions.Next(AdhocTransition.Restore, Ark, false), Is.EqualTo(Ny));
    }

    [Test]
    public void NoOps_AreExactlyTheTargetStateCases()
    {
        var noOps = (from a in Enum.GetValues<AdhocTransition>()
                     from s in Enum.GetValues<AdhocTaskStatus>()
                     where AdhocTransitions.IsNoOp(a, s)
                     select (a, s)).ToList();

        Assert.That(noOps, Is.EquivalentTo(new[]
        {
            (AdhocTransition.Complete, Udf),
            (AdhocTransition.Uncomplete, Fordel),
            (AdhocTransition.Uncomplete, Ny),
            (AdhocTransition.Uncomplete, Igang),
            (AdhocTransition.Archive, Ark),
        }));
    }

    [Test]
    public void ApplyStatus_KeepsTheBooleansInSync()
    {
        var task = new AdhocTaskEntity();
        AdhocTransitions.ApplyStatus(task, Udf);
        Assert.That((task.Status, task.Completed, task.Archived), Is.EqualTo((Udf, true, false)));

        task.CompletedAt = DateTime.UtcNow;
        AdhocTransitions.ApplyStatus(task, Ark);
        Assert.That((task.Completed, task.Archived), Is.EqualTo((true, true)));

        task.CompletedAt = null;
        AdhocTransitions.ApplyStatus(task, Ark);
        Assert.That((task.Completed, task.Archived), Is.EqualTo((false, true)));

        AdhocTransitions.ApplyStatus(task, Igang);
        Assert.That((task.Completed, task.Archived), Is.EqualTo((false, false)));
    }
}
