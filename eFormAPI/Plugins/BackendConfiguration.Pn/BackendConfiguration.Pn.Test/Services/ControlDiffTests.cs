#nullable enable
using System.Collections.Generic;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using Microting.eForm.Infrastructure.Models;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>A re-run compares what the rollout last wrote on the link with what it wants now (p3s4).</summary>
[TestFixture]
public class ControlDiffTests
{
    private static ControlTaskLink Link() => new()
    {
        WrittenName = "Vandsystem", WrittenCheckListId = 10, WrittenRepeatType = 2, WrittenRepeatEvery = 1,
        WrittenWorkerTagId = 5, State = ControlState.NotStarted
    };

    private static DesiredControl Desired(string name = "Vandsystem", int checkListId = 10, int repeatType = 2,
        int repeatEvery = 1, int workerTagId = 5) =>
        new(1, 2, null, 0, ControlTaskPart.Main, checkListId,
            new List<CommonTranslationsModel> { new() { LanguageId = 1, Name = name } }, name,
            new ControlRhythm(repeatType, repeatEvery), null, workerTagId);

    [Test]
    public void Compare_AllEqual_None() =>
        Assert.That(ControlDiff.Compare(Link(), Desired()), Is.EqualTo(ControlDifference.None));

    [Test]
    public void Compare_EachName() =>
        Assert.That(ControlDiff.Compare(Link(), Desired(name: "Drikkevand")), Is.EqualTo(ControlDifference.Name));

    [Test]
    public void Compare_EachForm() =>
        Assert.That(ControlDiff.Compare(Link(), Desired(checkListId: 11)), Is.EqualTo(ControlDifference.Form));

    [Test]
    public void Compare_EachRhythm()
    {
        Assert.That(ControlDiff.Compare(Link(), Desired(repeatType: 3)), Is.EqualTo(ControlDifference.Rhythm));
        Assert.That(ControlDiff.Compare(Link(), Desired(repeatEvery: 2)), Is.EqualTo(ControlDifference.Rhythm));
    }

    [Test]
    public void Compare_EachGroup() =>
        Assert.That(ControlDiff.Compare(Link(), Desired(workerTagId: 6)), Is.EqualTo(ControlDifference.Group));

    [Test]
    public void Compare_Several_AllFlagsSet() =>
        Assert.That(ControlDiff.Compare(Link(), Desired("Drikkevand", 11, 3, 1, 6)),
            Is.EqualTo(ControlDifference.Name | ControlDifference.Form | ControlDifference.Rhythm |
                       ControlDifference.Group));

    [Test]
    public void Describe_RhythmChange_HverUgeToHverMaaned()
    {
        var desired = Desired(repeatType: 3);

        Assert.That(ControlDiff.Describe(ControlDiff.Compare(Link(), desired), Link(), desired),
            Is.EqualTo(new[] { "Hver uge → Hver måned" }));
    }

    [Test]
    public void Describe_NameAndGroup_InOrder_WithGroupNames()
    {
        var desired = Desired(name: "Drikkevand", workerTagId: 6);
        var names = new Dictionary<int, string> { [5] = "Staldfolk", [6] = "Mark" };

        Assert.That(ControlDiff.Describe(ControlDiff.Compare(Link(), desired), Link(), desired, names.GetValueOrDefault),
            Is.EqualTo(new[] { "Navn: Vandsystem → Drikkevand", "Gruppe: Staldfolk → Mark" }));
    }

    [Test]
    public void Describe_None_Empty() =>
        Assert.That(ControlDiff.Describe(ControlDifference.None, Link(), Desired()), Is.Empty);

    [Test]
    public void SamePending_SameRhythmAndGroup_TextIgnored() =>
        Assert.That(ControlChangeApplier.SamePending(
            "{\"repeatType\":3,\"repeatEvery\":1,\"workerTagId\":7,\"text\":\"Gruppe: A → B\"}",
            "{\"repeatType\":3,\"repeatEvery\":1,\"workerTagId\":7,\"text\":\"Gruppe: A → C\"}"), Is.True);

    [TestCase("42")]
    [TestCase("[1, 2]")]
    [TestCase("\"Hver uge\"")]
    [TestCase("Flere mulige opgaver: 1, 2")]
    public void SamePending_NotAPendingChangeObject_NotTheSame(string other) =>
        Assert.That(ControlChangeApplier.SamePending(
            "{\"repeatType\":3,\"repeatEvery\":1,\"workerTagId\":7,\"text\":\"x\"}", other), Is.False);
}
