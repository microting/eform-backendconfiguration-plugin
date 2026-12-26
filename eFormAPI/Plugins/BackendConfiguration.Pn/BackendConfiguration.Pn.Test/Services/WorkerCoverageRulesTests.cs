#nullable enable
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// R10's pure rule: a group with duties on a property keeps an active member with access there; the last Miljøteam
/// member is offered a successor but may be left without one (M9).
/// </summary>
[TestFixture]
public class WorkerCoverageRulesTests
{
    private const int Leaving = 1;
    private const int Other = 2;
    private const int Property = 10;
    private const int Group = 20;
    private const int Miljoeteam = 30;
    private static readonly CoveragePair Pair = new(Property, Group);
    private static readonly CoveragePair MiljoeteamPair = new(Property, Miljoeteam);

    private static CoverageChange Resign(params int[] tagIds) => new(Leaving, tagIds, [Property], [], [], true);

    private static Dictionary<CoveragePair, HashSet<int>> Members(params (CoveragePair Pair, int[] Sites)[] rows) =>
        rows.ToDictionary(x => x.Pair, x => x.Sites.ToHashSet());

    private static Dictionary<CoveragePair, PairDuties> Duties(params (CoveragePair Pair, PairDuties Duties)[] rows) =>
        rows.ToDictionary(x => x.Pair, x => x.Duties);

    [Test]
    public void Gaps_LastMemberWithOpenTasksResigns_IsARequiredGap()
    {
        var gaps = WorkerCoverageRules.Gaps([Resign(Group)], Members((Pair, [Leaving])),
            Duties((Pair, new PairDuties(3, 0))), null);

        Assert.That(gaps, Has.Count.EqualTo(1));
        Assert.That(gaps[0].Pair, Is.EqualTo(Pair));
        Assert.That(gaps[0].Required, Is.True);
        Assert.That(gaps[0].Duties.OpenCount, Is.EqualTo(3));
    }

    [Test]
    public void Gaps_ARolloutAloneCounts()
    {
        var gaps = WorkerCoverageRules.Gaps([Resign(Group)], Members((Pair, [Leaving])),
            Duties((Pair, new PairDuties(0, 1))), null);

        Assert.That(gaps.Single().Required, Is.True);
    }

    [Test]
    public void Gaps_AnotherMemberWithAccessStays_NoGap()
    {
        var gaps = WorkerCoverageRules.Gaps([Resign(Group)], Members((Pair, [Leaving, Other])),
            Duties((Pair, new PairDuties(3, 0))), null);

        Assert.That(gaps, Is.Empty);
    }

    [Test]
    public void Gaps_TwoWorkersOfOneRequestLeaveThePair_IsAGap()
    {
        CoverageChange[] changes = [Resign(Group), new(Other, [Group], [Property], [], [], true)];

        var gaps = WorkerCoverageRules.Gaps(changes, Members((Pair, [Leaving, Other])),
            Duties((Pair, new PairDuties(1, 0))), null);

        Assert.That(gaps, Has.Count.EqualTo(1));
    }

    [Test]
    public void Gaps_GroupWithoutDuties_NoGap()
    {
        var gaps = WorkerCoverageRules.Gaps([Resign(Group)], Members((Pair, [Leaving])), Duties(), null);

        Assert.That(gaps, Is.Empty);
    }

    [Test]
    public void Gaps_LastMiljoeteamMemberWithoutDuties_IsAMiljoeteamGap()
    {
        var gaps = WorkerCoverageRules.Gaps([Resign(Miljoeteam)], Members((MiljoeteamPair, [Leaving])), Duties(),
            Miljoeteam);

        Assert.That(gaps.Single().Required, Is.False);
    }

    [Test]
    public void Gaps_NotALiveMember_LosesNothing()
    {
        var gaps = WorkerCoverageRules.Gaps([Resign(Group)], Members((Pair, [Other])),
            Duties((Pair, new PairDuties(3, 0))), null);

        Assert.That(gaps, Is.Empty);
    }

    [Test]
    public void Loses_Redigér_OnlyThePairsOfTheRemovedGroupOrProperty()
    {
        var change = new CoverageChange(Leaving, [Group, Miljoeteam], [Property, 11], [Group], [11], false);

        Assert.Multiple(() =>
        {
            Assert.That(WorkerCoverageRules.Loses(change, new CoveragePair(Property, Group)), Is.True);
            Assert.That(WorkerCoverageRules.Loses(change, new CoveragePair(11, Miljoeteam)), Is.True);
            Assert.That(WorkerCoverageRules.Loses(change, new CoveragePair(Property, Miljoeteam)), Is.False);
        });
    }

    private static readonly CoverageGap Required = new(Pair, true, new PairDuties(1, 0));
    private static readonly CoverageGap MiljoeteamGap = new(MiljoeteamPair, false, default);
    private static readonly HashSet<int> LeavingSites = [Leaving];
    private static readonly HashSet<int> ActiveSites = [Leaving, Other];

    private static WorkerTakeoverModel Takeover(CoveragePair pair, int successor) =>
        new() { PropertyId = pair.PropertyId, TagId = pair.TagId, SuccessorSiteId = successor };

    [Test]
    public void Resolve_RequiredGapWithoutTakeover_IsUnresolved_EvenWithSkip()
    {
        var resolution = WorkerCoverageRules.Resolve([Required], [], true, LeavingSites, ActiveSites);

        Assert.That(resolution.Unresolved, Is.True);
        Assert.That(resolution.Invalid, Is.False);
    }

    [Test]
    public void Resolve_MiljoeteamGap_NeedsATakeoverOrSkip()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WorkerCoverageRules.Resolve([MiljoeteamGap], null, false, LeavingSites, ActiveSites).Unresolved,
                Is.True);
            var skipped = WorkerCoverageRules.Resolve([MiljoeteamGap], null, true, LeavingSites, ActiveSites);
            Assert.That(skipped.Unresolved, Is.False);
            Assert.That(skipped.Moves, Is.Empty);
        });
    }

    [Test]
    public void Resolve_EveryGapTakenOver_GivesTheMoves()
    {
        var resolution = WorkerCoverageRules.Resolve([Required, MiljoeteamGap],
            [Takeover(Pair, Other), Takeover(MiljoeteamPair, Other)], false, LeavingSites, ActiveSites);

        Assert.That(resolution.Unresolved, Is.False);
        Assert.That(resolution.Moves, Has.Count.EqualTo(2));
    }

    [Test]
    public void Resolve_ATakeoverForAPairThatIsNoGap_IsIgnored()
    {
        var resolution = WorkerCoverageRules.Resolve([], [Takeover(Pair, Other)], false, LeavingSites, ActiveSites);

        Assert.That(resolution.Moves, Is.Empty);
        Assert.That(resolution.Unresolved, Is.False);
    }

    [TestCase(Leaving, TestName = "Resolve_TheLeavingWorkerAsSuccessor_IsInvalid")]
    [TestCase(99, TestName = "Resolve_ASuccessorWhoIsNotActive_IsInvalid")]
    public void Resolve_BadSuccessor_IsInvalid(int successor)
    {
        var resolution = WorkerCoverageRules.Resolve([Required], [Takeover(Pair, successor)], false, LeavingSites,
            ActiveSites);

        Assert.That(resolution.Invalid, Is.True);
        Assert.That(resolution.Moves, Is.Empty);
    }
}
