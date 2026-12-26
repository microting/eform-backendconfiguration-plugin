#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

/// <summary>The rules of <see cref="PartSixCTableGuard"/>, pinned.</summary>
[TestFixture]
public class PartSixCTableGuardTests
{
    private const string Other = "BackendConfiguration.Pn.Integration.Test.BackendConfigurationAdhocServiceTests";
    private const string Mine = NewTableGuard.PartThreeNamespace + ".SharedAreasAdhocTests";

    [TestCase("SELECT `a`.`Id` FROM `AdhocAreaPlaces` AS `a`")]
    [TestCase("INSERT INTO `AreaRulePlaces` (`AreaRuleId`) VALUES (1)")]
    [TestCase("SELECT 1 FROM `SharedAreaSwitchRunVersions`")]
    public void StatementOutsidePartThree_IsAnOffence(string statement) =>
        Assert.That(PartSixCTableGuard.IsOffence(statement, Other), Is.True);

    [Test]
    public void StatementInsidePartThree_IsNot() =>
        Assert.That(PartSixCTableGuard.IsOffence("SELECT `a`.`Id` FROM `AdhocAreaPlaces` AS `a`", Mine), Is.False);

    [TestCase("SELECT `a`.`Id` FROM `AdhocAreas` AS `a`")]
    [TestCase("SELECT `a`.`Id` FROM `AdhocAreaPlacesOld` AS `a`")]
    public void OtherTables_AreNot(string statement) =>
        Assert.That(PartSixCTableGuard.IsOffence(statement, Other), Is.False);

    [Test]
    public void SchemaDdl_IsNot() =>
        Assert.That(PartSixCTableGuard.IsOffence("CREATE TABLE `AdhocAreaPlaces` (`Id` int NOT NULL)", Other),
            Is.False);
}
