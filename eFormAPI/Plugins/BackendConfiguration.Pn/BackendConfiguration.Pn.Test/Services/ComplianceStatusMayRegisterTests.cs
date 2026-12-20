using System;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The rule shared by the Status tab's CanRegister and "Udfør fra kontoret" (F5). A removed Compliance row that is not
/// done never reaches the round panel (it is a retracted round), so that arm is pinned here.
/// </summary>
[TestFixture]
public class ComplianceStatusMayRegisterTests
{
    private static readonly DateTime Today = new(2026, 12, 19);

    [Test]
    public void Running_DeployedLiveRoundDueByToday_MayRegister()
    {
        Assert.That(ComplianceStatusService.MayRegister(ControlEffectiveState.Running, true, true, Today.AddDays(-1),
            Today), Is.True);
        Assert.That(ComplianceStatusService.MayRegister(ControlEffectiveState.Running, true, true, Today, Today),
            Is.True, "a round due today may be registered");
    }

    [TestCase(ControlEffectiveState.Closed)]
    [TestCase(ControlEffectiveState.DeletedOutside)]
    public void ClosedOrDeletedOutside_Refused(ControlEffectiveState state) =>
        Assert.That(ComplianceStatusService.MayRegister(state, true, true, Today.AddDays(-1), Today), Is.False);

    [Test]
    public void NeverDeployed_Refused() =>
        Assert.That(ComplianceStatusService.MayRegister(ControlEffectiveState.Running, false, true, Today.AddDays(-1),
            Today), Is.False);

    [Test]
    public void RemovedCompliance_Refused() =>
        Assert.That(ComplianceStatusService.MayRegister(ControlEffectiveState.Running, true, false, Today.AddDays(-1),
            Today), Is.False);

    [Test]
    public void FutureDeadline_Refused() =>
        Assert.That(ComplianceStatusService.MayRegister(ControlEffectiveState.Running, true, true, Today.AddDays(1),
            Today), Is.False);
}
