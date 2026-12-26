#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

/// <summary>The rules of <see cref="PartEightTableGuard"/>, pinned.</summary>
[TestFixture]
public class PartEightTableGuardTests
{
    private const string Snapshot = "SELECT `w`.`Id`, `w`.`SiteId`, `w`.`Initials` FROM `WorkerProfiles` AS `w`";
    private const string Baseline = "BackendConfiguration.Pn.Integration.Test.ControlSets.ControlSetsBaselineRecordingTests";
    private const string Other = "BackendConfiguration.Pn.Integration.Test.SomeOldPageTests";

    [Test]
    public void ReadOutsidePartEight_IsAnOffence() =>
        Assert.That(PartEightTableGuard.IsOffence(Snapshot, Other), Is.True);

    [Test]
    public void ReadInsidePartEight_IsNot() =>
        Assert.That(PartEightTableGuard.IsOffence(Snapshot,
            PartEightTableGuard.PartEightNamespace + ".ComplianceWorkersServiceTests"), Is.False);

    [TestCase(Snapshot)]
    [TestCase(Snapshot + "\n")]
    [TestCase("SELECT `w`.`Id`, `w`.`SiteId`\nFROM `WorkerProfiles` AS `w`;")]
    public void BaselineWholeTableSnapshot_IsNot(string statement) =>
        Assert.That(PartEightTableGuard.IsOffence(statement, Baseline), Is.False);

    [TestCase(Snapshot + " WHERE `w`.`SiteId` = 1")]
    [TestCase(Snapshot + " INNER JOIN `WorkerRoles` AS `r` ON `w`.`RoleId` = `r`.`Id`")]
    [TestCase("INSERT INTO `WorkerProfiles` (`SiteId`) VALUES (1)")]
    public void BaselineFilteredReadOrWrite_IsAnOffence(string statement) =>
        Assert.That(PartEightTableGuard.IsOffence(statement, Baseline), Is.True);

    [Test]
    public void SchemaDdl_IsNot() =>
        Assert.That(PartEightTableGuard.IsOffence("CREATE TABLE `WorkerProfiles` (`Id` int NOT NULL)", Other), Is.False);
}
