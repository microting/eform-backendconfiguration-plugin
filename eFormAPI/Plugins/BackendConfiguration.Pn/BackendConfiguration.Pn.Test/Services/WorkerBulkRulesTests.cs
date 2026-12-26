#nullable enable
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>R13's bulk "Tildel", the pure part: what each mode makes of a worker's ids, and what it takes off.</summary>
[TestFixture]
public class WorkerBulkRulesTests
{
    private static readonly int[] Current = [1, 2];
    private static readonly int[] Chosen = [2, 3];

    [TestCase(WorkerBulkModes.Add, new[] { 1, 2, 3 }, new int[0])]
    [TestCase(WorkerBulkModes.Replace, new[] { 2, 3 }, new[] { 1 })]
    [TestCase(WorkerBulkModes.Remove, new[] { 1 }, new[] { 2 })]
    public void After_And_Lost_FollowTheMode(string mode, int[] after, int[] lost)
    {
        Assert.That(WorkerBulkRules.After(Current, Chosen, mode), Is.EquivalentTo(after));
        Assert.That(WorkerBulkRules.Lost(Current, Chosen, mode), Is.EquivalentTo(lost));
    }

    [Test]
    public void Lost_ReplaceWithTheSameIds_LosesNothing() =>
        Assert.That(WorkerBulkRules.Lost(Current, [2, 1], WorkerBulkModes.Replace), Is.Empty);

    [Test]
    public void Lost_RemoveOfIdsTheWorkerDoesNotHave_LosesNothing() =>
        Assert.That(WorkerBulkRules.Lost(Current, [7], WorkerBulkModes.Remove), Is.Empty);

    [Test]
    public void After_DuplicatesCollapse() =>
        Assert.That(WorkerBulkRules.After([1, 1], [1, 3, 3], WorkerBulkModes.Add), Is.EquivalentTo(new[] { 1, 3 }));

    [Test]
    public void Validate_AValidCall_HasNoErrors() =>
        Assert.That(WorkerBulkRules.Validate([1], [2], WorkerBulkModes.Replace, removeAllowed: false), Is.Empty);

    [Test]
    public void Validate_NothingChosen_IsRefused() =>
        Assert.That(WorkerBulkRules.Validate([1], [], WorkerBulkModes.Add, removeAllowed: false),
            Is.EqualTo(new[] { ComplianceWorkerErrors.BulkNothingChosen }));

    [Test]
    public void Validate_NoWorkers_IsRefused() =>
        Assert.That(WorkerBulkRules.Validate([], [2], WorkerBulkModes.Add, removeAllowed: false),
            Is.EqualTo(new[] { ComplianceWorkerErrors.NotFound }));

    [TestCase(WorkerBulkModes.Remove, false, true)]
    [TestCase(WorkerBulkModes.Remove, true, false)]
    [TestCase("move", true, true)]
    [TestCase(null, true, true)]
    public void Validate_Mode(string? mode, bool removeAllowed, bool refused) =>
        Assert.That(WorkerBulkRules.Validate([1], [2], mode, removeAllowed),
            refused ? Is.EqualTo(new[] { ComplianceWorkerErrors.BulkModeInvalid }) : Is.Empty);
}
