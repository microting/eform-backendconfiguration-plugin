using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// "The task decides, the link remembers" (spec section 7): the state the Planlægning tab shows for every pair of the
/// link's state and the task's active flag (null = the task is removed), and its Danish text.
/// </summary>
[TestFixture]
public class ControlEffectiveStateTests
{
    [TestCase(ControlState.NotStarted, false, ControlEffectiveState.NotStarted, "Ikke startet")]
    [TestCase(ControlState.NotStarted, true, ControlEffectiveState.RunningOutside, "Kører (startet uden for Compliance)")]
    [TestCase(ControlState.NotStarted, null, ControlEffectiveState.DeletedOutside, "Slettet uden for Compliance")]
    [TestCase(ControlState.Running, true, ControlEffectiveState.Running, "Kører")]
    [TestCase(ControlState.Running, false, ControlEffectiveState.PausedOutside, "Sat på pause uden for Compliance")]
    [TestCase(ControlState.Running, null, ControlEffectiveState.DeletedOutside, "Slettet uden for Compliance")]
    [TestCase(ControlState.Paused, false, ControlEffectiveState.Paused, "Sat på pause")]
    [TestCase(ControlState.Paused, true, ControlEffectiveState.RunningOutside, "Kører (startet uden for Compliance)")]
    [TestCase(ControlState.Paused, null, ControlEffectiveState.DeletedOutside, "Slettet uden for Compliance")]
    [TestCase(ControlState.Closed, false, ControlEffectiveState.Closed, "Lukket")]
    [TestCase(ControlState.Closed, true, ControlEffectiveState.Closed, "Lukket")]
    [TestCase(ControlState.Closed, null, ControlEffectiveState.Closed, "Lukket")]
    public void Read_EveryPair(ControlState link, bool? taskActive, ControlEffectiveState expected, string danish)
    {
        var state = ControlEffectiveStateReader.Read(link, taskActive);

        Assert.That(state, Is.EqualTo(expected));
        Assert.That(ControlEffectiveStateReader.Danish(state), Is.EqualTo(danish));
    }

    [TestCase(ControlState.NotStarted, "Ikke oprettet endnu")]
    [TestCase(ControlState.Running, "Ikke oprettet endnu")]
    public void Read_TaskNotCreatedYet_IsItsOwnState(ControlState link, string danish)
    {
        // AreaRulePlanningId 0: the rollout's create is still running or failed; it is not a deleted task.
        var state = ControlEffectiveStateReader.Read(link, null, taskCreated: false);

        Assert.That(state, Is.EqualTo(ControlEffectiveState.NotCreated));
        Assert.That(ControlEffectiveStateReader.Danish(state), Is.EqualTo(danish));
        Assert.That(ControlEffectiveStateReader.LinkStateFrom(state, link), Is.EqualTo(link), "nothing to follow");
    }

    [Test]
    public void Read_ClosedBeatsNotCreated() =>
        Assert.That(ControlEffectiveStateReader.Read(ControlState.Closed, null, taskCreated: false),
            Is.EqualTo(ControlEffectiveState.Closed));

    [TestCase(ControlEffectiveState.NotStarted, ControlState.NotStarted)]
    [TestCase(ControlEffectiveState.Running, ControlState.Running)]
    [TestCase(ControlEffectiveState.Paused, ControlState.Paused)]
    [TestCase(ControlEffectiveState.Closed, ControlState.Closed)]
    [TestCase(ControlEffectiveState.PausedOutside, ControlState.Paused)]
    [TestCase(ControlEffectiveState.RunningOutside, ControlState.Running)]
    public void LinkStateFrom_TheTaskDecides(ControlEffectiveState effective, ControlState expected) =>
        Assert.That(ControlEffectiveStateReader.LinkStateFrom(effective, ControlState.NotStarted), Is.EqualTo(expected));

    [Test]
    public void LinkStateFrom_DeletedOutside_KeepsTheLinkState() =>
        Assert.That(ControlEffectiveStateReader.LinkStateFrom(ControlEffectiveState.DeletedOutside, ControlState.Running),
            Is.EqualTo(ControlState.Running));
}
