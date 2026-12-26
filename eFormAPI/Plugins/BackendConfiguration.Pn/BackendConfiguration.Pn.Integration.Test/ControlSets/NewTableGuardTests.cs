namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using Microsoft.EntityFrameworkCore;

/// <summary>
/// Pins the rules of <see cref="NewTableGuard"/>: what it reports, and what it lets through. The guard's own
/// statement is sent from a pretended class outside part 3, because this fixture is part 3 and would be exempt.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class NewTableGuardTests : TestBaseSetup
{
    private const string Outsider = "BackendConfiguration.Pn.Integration.Test.SomeOtherTests";

    /// <summary>Sends a statement as a test of <paramref name="testClass"/> would; the table need not exist.</summary>
    private async Task SendAsync(string testClass, string sql)
    {
        using var _ = NewTableGuard.Pretend(testClass);
        try
        {
            await BackendConfigurationPnDbContext!.Database.ExecuteSqlRawAsync(sql);
        }
        catch (Exception)
        {
            // "Table doesn't exist" is expected before the migration; the guard sees the command first.
        }
    }

    [Test]
    public async Task NewTableGuard_ReportsAStatementOnANewTable()
    {
        await SendAsync(Outsider, "SELECT 1 FROM ControlSets");

        var found = NewTableGuard.Offences.Where(x => x.TestClass == Outsider).ToList();
        try
        {
            Assert.That(found, Has.Count.EqualTo(1));
            Assert.That(found[0].Statement, Is.EqualTo("SELECT 1 FROM ControlSets"));
            Assert.That(found[0].TestName, Is.EqualTo(nameof(NewTableGuard_ReportsAStatementOnANewTable)));
        }
        finally
        {
            NewTableGuard.Forget(Outsider);
        }

        Assert.That(NewTableGuard.Offences.Where(x => x.TestClass == Outsider), Is.Empty, "cleared");
    }

    [Test]
    public async Task NewTableGuard_LetsPartThreesOwnFixturesThrough()
    {
        try
        {
            await BackendConfigurationPnDbContext!.Database.ExecuteSqlRawAsync("SELECT 1 FROM ControlRollouts");
        }
        catch (Exception)
        {
            // the table does not exist yet
        }

        Assert.That(NewTableGuard.Offences.Where(x => x.TestClass.StartsWith(NewTableGuard.PartThreeNamespace)), Is.Empty);
    }

    [TestCase("SELECT 1 FROM ControlSets", Outsider, true)]
    [TestCase("SELECT * FROM `ControlSetVersions` AS `c`", Outsider, true)]
    [TestCase("INSERT INTO `PropertyLocationModules` (`Id`) VALUES (1)", Outsider, true)]
    [TestCase("SELECT 1 FROM `ControlOwnPointForms`", Outsider, true)]
    [TestCase("SELECT 1 FROM `ControlTemplateDrafts`", Outsider, true)]
    [TestCase("SELECT 1 FROM `ControlSets`", "BackendConfiguration.Pn.Integration.Test.ControlSets.AnyTests", false)]
    [TestCase("SELECT 1 FROM `ControlSets`", "BackendConfiguration.Pn.Integration.Test.ComplianceModuleSwitchOnTests", false)]
    [TestCase("SELECT 1 FROM `ControlSets`", "BackendConfiguration.Pn.Integration.Test.ComplianceTemplateWriterTests", false)]
    [TestCase("SELECT 1 FROM `ControlSets`", "BackendConfiguration.Pn.Integration.Test.LockedTemplateTests", false)]
    [TestCase("SELECT 1 FROM `ControlSets`", "BackendConfiguration.Pn.Integration.Test.TemplateTranslationTests", false)]
    [TestCase("-- control-cleanup-probe\nSELECT 1 FROM `ControlSets`", Outsider, false)]
    // Part 2's tables and look-alikes are not new tables.
    [TestCase("SELECT 1 FROM `ControlTemplates`", Outsider, false)]
    [TestCase("SELECT 1 FROM `ControlFolders`", Outsider, false)]
    [TestCase("SELECT 1 FROM `MyControlSets`", Outsider, false)]
    [TestCase("SELECT 1 FROM `Compliances`", Outsider, false)]
    // Schema DDL from migrations is not tenant access; reads and writes still are, also inside a batch.
    [TestCase("CREATE TABLE `ControlSets` (`Id` int NOT NULL)", Outsider, false)]
    [TestCase("  -- migration\n CREATE UNIQUE INDEX `IX_ControlTaskLinks_A` ON `ControlTaskLinks` (`A`)", Outsider, false)]
    [TestCase("ALTER TABLE `ControlSets` ADD `X` int NULL", Outsider, false)]
    [TestCase("DROP TABLE `ControlSets`", Outsider, false)]
    [TestCase("INSERT INTO `__EFMigrationsHistory` (`MigrationId`) VALUES ('20261217_AddControlSetsTables')", Outsider, false)]
    [TestCase("CREATE TABLE `ControlSets` (`Id` int NOT NULL);\nCREATE INDEX `IX_A` ON `ControlSets` (`Id`);", Outsider, false)]
    [TestCase("SELECT * FROM `ControlSets`", Outsider, true)]
    [TestCase("CREATE TABLE `ControlSets` (`Id` int NOT NULL); SELECT * FROM `ControlSets`;", Outsider, true)]
    [TestCase("CREATE TABLE `Other` (`Id` int); INSERT INTO `ControlSets` (`Id`) VALUES (1);", Outsider, true)]
    // Bypass attempts: only plain DDL and history bookkeeping are exempt.
    [TestCase("CREATE TABLE `x` AS SELECT * FROM `ControlSets`", Outsider, true)]
    [TestCase("CREATE TABLE `x` SELECT * FROM `ControlSets`", Outsider, true)]
    [TestCase("INSERT INTO `x` SELECT * FROM `ControlSets`", Outsider, true)]
    [TestCase("/*!50000 SELECT * FROM `ControlSets` */", Outsider, true)]
    [TestCase("/* c */ SELECT * FROM `ControlSets`", Outsider, true)]
    [TestCase("# c\nSELECT * FROM `ControlSets`", Outsider, true)]
    [TestCase("--c\nSELECT * FROM `ControlSets`", Outsider, true)]
    [TestCase("SELECT * FROM `ControlSets` WHERE 1 IN (SELECT 1 FROM `__EFMigrationsHistory`)", Outsider, true)]
    [TestCase("SELECT * FROM `ControlSets` -- __EFMigrationsHistory", Outsider, true)]
    [TestCase("create table `ControlSets` (`Id` int NOT NULL)", Outsider, false)]
    [TestCase("DROP INDEX `IX_ControlSets_SourceKey` ON `ControlSets`", Outsider, false)]
    [TestCase("SELECT `MigrationId` FROM `__EFMigrationsHistory` ORDER BY `MigrationId`", Outsider, false)]
    public void IsOffence_FollowsTheRules(string sql, string testClass, bool expected) =>
        Assert.That(NewTableGuard.IsOffence(sql, testClass), Is.EqualTo(expected));

    // Part 6: Halebid keeps its places on the shared areas and uses them without the Compliance switch.
    [Test]
    public void Guard_TailBiteNamespace_NotReported()
    {
        Assert.That(NewTableGuard.IsOffence("INSERT INTO `PropertyLocations` (`Id`) VALUES (1)",
            "BackendConfiguration.Pn.Integration.Test.TailBite.TailBiteSetupServiceTests"), Is.False);
        Assert.That(NewTableGuard.IsOffence("SELECT 1 FROM `PropertyLocationModules`",
            "BackendConfiguration.Pn.Integration.Test.TailBite.Nested.AnyTests"), Is.True, "only the namespace itself");
    }

    [Test]
    public void Guard_TailBiteAreasTag_NotReported()
    {
        Assert.That(NewTableGuard.TailBiteAreasTag, Is.EqualTo("tailbite-areas"));
        Assert.That(NewTableGuard.IsOffence(
            "-- tailbite-areas\n\nSELECT `p`.`Id` FROM `PropertyLocations` AS `p` WHERE EXISTS (SELECT 1 FROM `PropertyLocationModules` AS `m`)",
            Outsider), Is.False);
        Assert.That(NewTableGuard.IsOffence("-- tailbite-areas\n\nSELECT 1 FROM `ControlTaskLinks`", Outsider), Is.True,
            "the tag covers the shared-area tables only");
        Assert.That(NewTableGuard.IsOffence("-- tailbite-areas\n\nSELECT 1 FROM `PropertyLocations` JOIN `ControlSets`", Outsider),
            Is.True, "a command that also names another new table is still reported");
    }

    [Test]
    public void Guard_NotificationLogOverviewClass_NotReported()
    {
        Assert.That(NewTableGuard.IsOffence("INSERT INTO `PropertyLocations` (`Id`) VALUES (1)",
            "BackendConfiguration.Pn.Integration.Test.NotificationLogOverviewTests"), Is.False);
        Assert.That(NewTableGuard.IsOffence("INSERT INTO `PropertyLocations` (`Id`) VALUES (1)",
            "BackendConfiguration.Pn.Integration.Test.NotificationLogServiceTests"), Is.True, "that one class only");
        Assert.That(NewTableGuard.IsOffence("INSERT INTO `PropertyLocationModuleVersions` (`Id`) VALUES (1)",
            "BackendConfiguration.Pn.Integration.Test.NotificationLogOverviewTests"), Is.False);
        Assert.That(NewTableGuard.IsOffence("SELECT 1 FROM `ControlSets`",
            "BackendConfiguration.Pn.Integration.Test.NotificationLogOverviewTests"), Is.True, "the shared-area tables only");
    }

    // R15: Kemi keeps its places on the shared areas and uses them without the Compliance switch.
    [Test]
    public void Guard_KemiTests_SharedAreasNotReported()
    {
        const string kemi = "BackendConfiguration.Pn.Integration.Test.ChemicalSharedAreasTests";
        Assert.That(NewTableGuard.IsOffence(
            "SELECT `c`.`Id` FROM `ChemicalPlaceDetails` AS `c` INNER JOIN `PropertyLocations` AS `p` ON `c`.`PropertyLocationId` = `p`.`Id`",
            kemi), Is.False);
        Assert.That(NewTableGuard.IsOffence("INSERT INTO `PropertyLocationModuleVersions` (`Id`) VALUES (1)", kemi), Is.False);
        Assert.That(NewTableGuard.IsOffence("SELECT 1 FROM `ControlSets`", kemi), Is.True, "the shared-area tables only");
        Assert.That(NewTableGuard.IsOffence("SELECT 1 FROM `PropertyLocations`",
            "BackendConfiguration.Pn.Integration.Test.Other.ChemicalTests"), Is.True, "the root test namespace only");
    }

    [Test]
    public void Guard_OtherNamespaceUntagged_StillReported()
    {
        Assert.That(NewTableGuard.IsOffence("SELECT `p`.`Id` FROM `PropertyLocations` AS `p`", Outsider), Is.True);
        Assert.That(NewTableGuard.IsOffence("SELECT 1 FROM `ControlSets`",
            "BackendConfiguration.Pn.Integration.Test.Other.TailBiteTests"), Is.True);
    }
}
