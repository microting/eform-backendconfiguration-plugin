using System;
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>P5: "Udført fra kontoret" counts the due, done rounds whose case the office registered, and sums up.</summary>
[TestFixture]
public class ControlStatusAggregatorOfficeDoneTests
{
    private static readonly DateTime Today = new(2026, 12, 19);

    private static ControlRound Round(int caseId, int planningId, DateTime deadline, bool done) =>
        new(caseId, planningId, 1, caseId, deadline, done, done ? deadline : null, null, false);

    private static StatusControl Control(int linkId, int planningId, int folderId) =>
        new(linkId, 1, 1, folderId, 0, $"Kontrol {linkId}", ControlEffectiveState.Running, [planningId]);

    private static StatusInput Input(IReadOnlyList<ControlRound> rounds, IReadOnlySet<int>? officeCaseIds) =>
        new([new StatusSet(1, "Miljøtilsyn", true)], [Control(10, 100, 1), Control(11, 101, 2)], rounds,
            new Dictionary<int, int>(), [],
            new Dictionary<int, StatusProperty> { [1] = new(1, "Gård A", "12345") },
            new Dictionary<int, string> { [1] = "Kontrolplan", [2] = "Gødning" },
            new Dictionary<int, string>(), Today, officeCaseIds);

    [Test]
    public void OfficeDone_OnlyDueDoneRegisteredRounds_SummedToTheSet()
    {
        var rounds = new[]
        {
            Round(1, 100, Today.AddDays(-3), true), // the office's
            Round(2, 100, Today.AddDays(-2), true), // the worker's
            Round(3, 100, Today.AddDays(-1), false), // registered but not done: cannot happen, never counted
            Round(4, 101, Today.AddDays(-1), true), // the office's, other control
            Round(5, 101, Today.AddDays(2), true) // the office's but not due yet
        };

        var set = ControlStatusAggregator.Tree(Input(rounds, new HashSet<int> { 1, 3, 4, 5 })).Single();

        var controls = set.Properties.Single().Groups.SelectMany(g => g.Controls).ToDictionary(c => c.LinkId);
        Assert.That(controls[10].Numbers.OfficeDone, Is.EqualTo(1));
        Assert.That(controls[11].Numbers.OfficeDone, Is.EqualTo(1));
        Assert.That(set.Numbers.OfficeDone, Is.EqualTo(2));
        Assert.That(set.Properties.Single().Numbers.OfficeDone, Is.EqualTo(2));
        Assert.That(ControlStatusAggregator.Totals(Input(rounds, new HashSet<int> { 1, 4 })).Single().Numbers.OfficeDone,
            Is.EqualTo(2));
    }

    [Test]
    public void OfficeDone_WithoutRegistrations_IsZero()
    {
        var set = ControlStatusAggregator.Tree(Input([Round(1, 100, Today.AddDays(-1), true)], null)).Single();

        Assert.That((set.Numbers.Done, set.Numbers.OfficeDone), Is.EqualTo((1, 0)));
    }
}
