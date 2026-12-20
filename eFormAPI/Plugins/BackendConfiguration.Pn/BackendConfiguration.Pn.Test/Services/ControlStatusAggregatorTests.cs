using System;
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class ControlStatusAggregatorTests
{
    private static readonly DateTime Today = new(2026, 12, 19);

    private static int _caseId;

    [SetUp]
    public void ResetCaseIds() => _caseId = 0;

    private static ControlRound Round(int planningId, DateTime deadline, bool done, int propertyId = 1) =>
        new(++_caseId, planningId, propertyId, _caseId, deadline, done, done ? deadline : null, null, false);

    private static StatusControl Control(int linkId, int planningId, int folderId = 1, int locationKey = 0,
        int propertyId = 1, string name = "Kontrol", params int[] extraPlanningIds) =>
        new(linkId, 1, propertyId, folderId, locationKey, name, ControlEffectiveState.Running, new[] { planningId }.Concat(extraPlanningIds).ToList());

    private static StatusInput Input(
        IReadOnlyList<StatusControl> controls, IReadOnlyList<ControlRound> rounds,
        IReadOnlyList<MissingArea> missing = null, IReadOnlyDictionary<int, int> followUps = null) =>
        new([new StatusSet(1, "Miljøtilsyn", true)], controls, rounds,
            followUps ?? new Dictionary<int, int>(), missing ?? [],
            new Dictionary<int, StatusProperty> { [1] = new(1, "Gård A", "12345") },
            new Dictionary<int, string> { [1] = "Kontrolplan", [2] = "Gødning" },
            new Dictionary<int, string> { [10] = "Stald 1", [11] = "Rum 2" },
            Today);

    [Test]
    public void Count_DueRule_TodayOpenNotDue_TodayDoneDue_YesterdayOpenNotDone()
    {
        var n = ControlStatusAggregator.Count(
        [
            Round(1, Today, false),
            Round(1, Today, true),
            Round(1, Today.AddDays(-1), false),
            Round(1, Today.AddDays(1), true)
        ], Today);

        Assert.That(n.Due, Is.EqualTo(2));
        Assert.That(n.Done, Is.EqualTo(1));
        Assert.That(n.NotDone, Is.EqualTo(1));
        Assert.That(n.Percent, Is.EqualTo(50));
    }

    [Test]
    public void Count_LateDone_IsDone()
    {
        var late = new ControlRound(1, 1, 1, 1, Today.AddDays(-10), true, Today.AddDays(-2), 5, false);
        var n = ControlStatusAggregator.Count([late], Today);
        Assert.That((n.Due, n.Done, n.NotDone, n.Percent), Is.EqualTo((1, 1, 0, 100)));
    }

    [Test]
    public void Count_NothingDue_PercentNull()
    {
        var n = ControlStatusAggregator.Count([Round(1, Today, false), Round(1, Today.AddDays(3), false)], Today);
        Assert.That(n.Due, Is.EqualTo(0));
        Assert.That(n.Percent, Is.Null);
    }

    [Test]
    public void Percent_OneOfEight_Is13()
    {
        var rounds = Enumerable.Range(1, 8).Select(i => Round(1, Today.AddDays(-i), i == 1)).ToList();
        Assert.That(ControlStatusAggregator.Count(rounds, Today).Percent, Is.EqualTo(13));
    }

    [Test]
    public void Tree_Levels_PropertyGroupAreaControl()
    {
        // The template sits in a subfolder of "Kontrolplan"; the caller has already resolved it to folder 1.
        var input = Input(
            [Control(100, 1, folderId: 1, locationKey: 10, name: "Staldkontrol"),
             Control(101, 2, folderId: 1, locationKey: 0, name: "Hele gården")],
            [Round(1, Today.AddDays(-1), true), Round(1, Today.AddDays(-2), false), Round(2, Today.AddDays(-1), true)],
            followUps: new Dictionary<int, int> { [100] = 2 });

        var set = ControlStatusAggregator.Tree(input).Single();
        var property = set.Properties.Single();
        var group = property.Groups.Single();
        var area = group.Areas.Single();

        Assert.That(set.IsLocked, Is.True);
        Assert.That(set.PropertyCount, Is.EqualTo(1));
        Assert.That((property.Name, property.Chr), Is.EqualTo(("Gård A", "12345")));
        Assert.That(group.Name, Is.EqualTo("Kontrolplan"));
        Assert.That(group.Controls.Select(c => c.LinkId), Is.EqualTo(new[] { 101 }));
        Assert.That((area.Name, area.PropertyLocationId, area.Missing), Is.EqualTo(("Stald 1", 10, false)));
        Assert.That(area.Controls.Single().StateText, Is.EqualTo("Kører"));
        Assert.That((area.Numbers.Done, area.Numbers.Due, area.Numbers.Percent), Is.EqualTo((1, 2, 50)));
        Assert.That((group.Numbers.Done, group.Numbers.Due, group.Numbers.Percent), Is.EqualTo((2, 3, 67)));
        Assert.That(set.Numbers.OpenFollowUps, Is.EqualTo(2));
        Assert.That(set.Numbers.ControlPoints, Is.EqualTo(2));
        Assert.That(set.Numbers.NotDone, Is.EqualTo(1));
    }

    [Test]
    public void Tree_OwnPointsRollIntoMain_CountedOnceAsControlPoint()
    {
        // Planning 1 = the Main link's task, planning 2 = its own point's task.
        var input = Input([Control(100, 1, extraPlanningIds: 2)],
            [Round(1, Today.AddDays(-1), true), Round(2, Today.AddDays(-1), false)]);

        var control = ControlStatusAggregator.Tree(input).Single().Properties.Single().Groups.Single().Controls.Single();

        Assert.That(control.Numbers.ControlPoints, Is.EqualTo(1));
        Assert.That((control.Numbers.Done, control.Numbers.Due), Is.EqualTo((1, 2)));
    }

    [Test]
    public void Tree_ClosedAndRecreated_RoundsOfBothGenerationsOneControlPoint()
    {
        // Generation 1 (planning 1) was closed; generation 2 (planning 3) is the current Main link.
        var input = Input([Control(200, 3, extraPlanningIds: 1)],
            [Round(1, Today.AddDays(-30), true), Round(3, Today.AddDays(-1), false)]);

        var set = ControlStatusAggregator.Tree(input).Single();

        Assert.That(set.Properties.Single().Groups.Single().Controls, Has.Count.EqualTo(1));
        Assert.That(set.Numbers.ControlPoints, Is.EqualTo(1));
        Assert.That((set.Numbers.Done, set.Numbers.Due), Is.EqualTo((1, 2)));
    }

    [Test]
    public void Tree_MissingArea_And_NoFolder_SortedLast()
    {
        var input = Input(
            [Control(100, 1, folderId: 0, name: "Uden mappe"),
             Control(101, 2, folderId: 2, locationKey: 11, name: "Rumkontrol"),
             Control(102, 3, folderId: 1, name: "Plan")],
            [Round(1, Today.AddDays(-1), true)],
            missing:
            [
                new MissingArea(1, 1, 2, PropertyLocationKind.Stable),
                new MissingArea(1, 1, 2, PropertyLocationKind.Outdoor)
            ]);

        var groups = ControlStatusAggregator.Tree(input).Single().Properties.Single().Groups;

        Assert.That(groups.Select(g => g.Name), Is.EqualTo(new[] { "Gødning", "Kontrolplan", "Uden kontrolområde" }));
        var areas = groups[0].Areas;
        Assert.That(areas.Select(a => a.Name), Is.EqualTo(new[] { "Rum 2", "Stald", "Udendørs" }));
        Assert.That(areas.Skip(1).All(a => a.Missing), Is.True);
        var zero = areas[1].Numbers;
        Assert.That((zero.Done, zero.Due, zero.Percent, zero.NotDone, zero.OpenFollowUps, zero.ControlPoints),
            Is.EqualTo((0, 0, (int?)null, 0, 0, 0)));
    }

    [Test]
    public void Totals_AreWeighted_NotAveraged()
    {
        var rounds = new List<ControlRound> { Round(1, Today.AddDays(-1), true) };
        rounds.AddRange(Enumerable.Range(1, 100).Select(i => Round(2, Today.AddDays(-i), false)));
        var input = Input([Control(100, 1, name: "A"), Control(101, 2, name: "B")], rounds);

        var row = ControlStatusAggregator.Totals(input).Single();

        Assert.That((row.Numbers.Done, row.Numbers.Due, row.Numbers.Percent), Is.EqualTo((1, 101, 1)));
        Assert.That(row.PropertyCount, Is.EqualTo(1));
    }

    [Test]
    public void Tree_PlanningIdHeldByTwoControls_FirstControlWins()
    {
        var input = Input([Control(100, 1, name: "A"), Control(101, 1, name: "B")],
            [Round(1, Today.AddDays(-1), true)]);

        var controls = ControlStatusAggregator.Tree(input).Single().Properties.Single().Groups.Single().Controls;

        Assert.That(controls.Single(c => c.LinkId == 100).Numbers.Due, Is.EqualTo(1));
        Assert.That(controls.Single(c => c.LinkId == 101).Numbers.Due, Is.EqualTo(0));
    }

    [Test]
    public void Tree_PropertyWithOnlyMissingAreas_ListedWithZeroNumbers()
    {
        var input = Input([], [], missing: [new MissingArea(1, 1, 2, PropertyLocationKind.Room)]);

        var set = ControlStatusAggregator.Tree(input).Single();
        var area = set.Properties.Single().Groups.Single().Areas.Single();

        Assert.That(set.PropertyCount, Is.EqualTo(1));
        Assert.That((area.Name, area.Missing, area.PropertyLocationId), Is.EqualTo(("Rum", true, (int?)null)));
        Assert.That(set.Numbers.ControlPoints, Is.Zero);
    }
}
