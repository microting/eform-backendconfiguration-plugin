#nullable enable
using System.Collections.Generic;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using Microting.eForm.Infrastructure.Models;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>A rename waits for "Anvend" on a Running or Paused control like a rhythm or group (René, 18 Dec).</summary>
[TestFixture]
public class ControlPendingNameTests
{
    private static ControlTaskLink Link() => new()
    {
        WrittenName = "Vandsystem", WrittenCheckListId = 10, WrittenRepeatType = 2, WrittenRepeatEvery = 1,
        WrittenWorkerTagId = 5, State = ControlState.Running
    };

    private static DesiredControl Desired(string name) =>
        new(1, 2, null, 0, ControlTaskPart.Main, 10,
            new List<CommonTranslationsModel> { new() { LanguageId = 1, Name = name } }, name,
            new ControlRhythm(2, 1), null, 5);

    [Test]
    public void WaitsForApply_HoldsTheName_NotTheForm()
    {
        Assert.That(ControlDiff.WaitsForApply.HasFlag(ControlDifference.Name), Is.True);
        Assert.That(ControlDiff.WaitsForApply.HasFlag(ControlDifference.Form), Is.False);
    }

    [Test]
    public void PendingJson_CarriesTheName_AndParseReadsIt()
    {
        var json = ControlChangeApplier.PendingJson(ControlDifference.Name, Link(), Desired("Drikkevand"));
        var pending = ControlPendingChange.Parse(json);

        Assert.That(pending, Is.Not.Null, "a rename alone is a pending change");
        Assert.That(pending!.Name, Is.EqualTo("Drikkevand"));
        Assert.That(pending.Text, Is.EqualTo("Navn: Vandsystem → Drikkevand"));
        Assert.That(pending.NameDiffersFrom(Link()), Is.True);
        Assert.That(pending.RhythmDiffersFrom(Link()) || pending.GroupDiffersFrom(Link()), Is.False);
    }

    [Test]
    public void PendingJson_LongNamesAndGroups_FitsThe1000Column_NameExact()
    {
        var link = Link();
        link.WrittenName = new string('A', 250);
        var desired = Desired(new string('B', 250)) with { Rhythm = new ControlRhythm(3, 1), WorkerTagId = 6 };
        var groups = new Dictionary<int, string> { [5] = new string('G', 250), [6] = "\"" + new string('H', 249) };

        var json = ControlChangeApplier.PendingJson(ControlDiff.WaitsForApply, link, desired, groups.GetValueOrDefault);
        var pending = ControlPendingChange.Parse(json);

        Assert.That(json.Length, Is.LessThanOrEqualTo(1000), "ControlTaskLink.PendingChange is varchar(1000)");
        Assert.That(pending, Is.Not.Null);
        Assert.That(pending!.Name, Is.EqualTo(new string('B', 250)), "the stored name stays exact");
        Assert.That((pending.RepeatType, pending.RepeatEvery, pending.WorkerTagId), Is.EqualTo(((int?)3, (int?)1, (int?)6)));
        Assert.That(pending.Text, Does.StartWith("Navn: … → " + new string('B', 250)), "the old name is dropped first");
        Assert.That(pending.Text, Does.EndWith("…"), "the rest is cut with an ellipsis");
    }

    [Test]
    public void PendingJson_ShortNames_TextWhole() =>
        Assert.That(ControlPendingChange.Parse(ControlChangeApplier.PendingJson(ControlDifference.Name, Link(),
            Desired("Drikkevand")))!.Text, Is.EqualTo("Navn: Vandsystem → Drikkevand"));

    [Test]
    public void Parse_OldPendingWithoutName_NoRename()
    {
        var pending = ControlPendingChange.Parse(
            "{\"repeatType\":3,\"repeatEvery\":1,\"workerTagId\":5,\"text\":\"Hver uge → Hver måned\"}");

        Assert.That(pending, Is.Not.Null);
        Assert.That(pending!.Name, Is.Null);
        Assert.That(pending.NameDiffersFrom(Link()), Is.False, "no rename to an empty name");
        Assert.That(pending.RhythmDiffersFrom(Link()), Is.True);
    }

    [Test]
    public void SamePending_DifferentName_NotTheSame() =>
        Assert.That(ControlChangeApplier.SamePending(
            "{\"repeatType\":2,\"repeatEvery\":1,\"workerTagId\":5,\"name\":\"A\",\"text\":\"x\"}",
            "{\"repeatType\":2,\"repeatEvery\":1,\"workerTagId\":5,\"name\":\"B\",\"text\":\"x\"}"), Is.False);

    [Test]
    public void SamePending_SameName_TextIgnored() =>
        Assert.That(ControlChangeApplier.SamePending(
            "{\"repeatType\":2,\"repeatEvery\":1,\"workerTagId\":5,\"name\":\"A\",\"text\":\"x\"}",
            "{\"repeatType\":2,\"repeatEvery\":1,\"workerTagId\":5,\"name\":\"A\",\"text\":\"y\"}"), Is.True);

    [Test]
    public void SamePending_NameOnOneSideOnly_NotTheSame() =>
        Assert.That(ControlChangeApplier.SamePending(
            "{\"repeatType\":2,\"repeatEvery\":1,\"workerTagId\":5,\"text\":\"x\"}",
            "{\"repeatType\":2,\"repeatEvery\":1,\"workerTagId\":5,\"name\":\"A\",\"text\":\"x\"}"), Is.False);
}
