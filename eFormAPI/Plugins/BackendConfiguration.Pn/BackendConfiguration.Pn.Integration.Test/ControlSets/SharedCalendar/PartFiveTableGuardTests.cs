namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using Microsoft.EntityFrameworkCore;

/// <summary>
/// Pins the rules of <see cref="PartFiveTableGuard"/>: what it reports, and what it lets through. The guard's own
/// statement is sent from a pretended class outside part 5, because this fixture is part 5 and would be exempt.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class PartFiveTableGuardTests : TestBaseSetup
{
    private const string Outsider = "BackendConfiguration.Pn.Integration.Test.SomeOtherTests";

    [Test]
    public async Task PartFiveTableGuard_ReportsAStatementOnAPartFiveTable()
    {
        using (PartFiveTableGuard.Pretend(Outsider))
        {
            try
            {
                await BackendConfigurationPnDbContext!.Database.ExecuteSqlRawAsync("SELECT 1 FROM SharedCalendarLinks");
            }
            catch (Exception)
            {
                // "Table doesn't exist" is expected before the migration; the guard sees the command first.
            }
        }

        var found = PartFiveTableGuard.Offences.Where(x => x.TestClass == Outsider).ToList();
        try
        {
            Assert.That(found, Has.Count.EqualTo(1));
            Assert.That(found[0].Statement, Is.EqualTo("SELECT 1 FROM SharedCalendarLinks"));
            Assert.That(found[0].TestName, Is.EqualTo(nameof(PartFiveTableGuard_ReportsAStatementOnAPartFiveTable)));
        }
        finally
        {
            PartFiveTableGuard.Forget(Outsider);
        }

        Assert.That(PartFiveTableGuard.Offences.Where(x => x.TestClass == Outsider), Is.Empty, "cleared");
    }

    [TestCase("SELECT 1 FROM `SharedCalendarLinks`", Outsider, true)]
    [TestCase("SELECT * FROM `SharedCalendarLinkVersions` AS `s`", Outsider, true)]
    [TestCase("INSERT INTO `SharedCalendarSets` (`Id`) VALUES (1)", Outsider, true)]
    [TestCase("SELECT 1 FROM `SharedCalendarSetVersions`", Outsider, true)]
    [TestCase("SELECT 1 FROM `SharedCalendarLinks`", "BackendConfiguration.Pn.Integration.Test.ControlSets.AnyTests", false)]
    // Only the one namespace is exempt: not part 2's switch-on prefixes, not the cleanup probe tag, not a sub-namespace.
    [TestCase("SELECT 1 FROM `SharedCalendarLinks`", "BackendConfiguration.Pn.Integration.Test.ComplianceModuleSwitchOnTests", true)]
    [TestCase("-- control-cleanup-probe\nSELECT 1 FROM `SharedCalendarLinks`", Outsider, true)]
    [TestCase("SELECT 1 FROM `SharedCalendarLinks`", "BackendConfiguration.Pn.Integration.Test.ControlSets.Sub.AnyTests", true)]
    // Part 3's tables and look-alikes are not part 5 tables.
    [TestCase("SELECT 1 FROM `ControlTaskLinks`", Outsider, false)]
    [TestCase("SELECT 1 FROM `SharedCalendarLinksArchive`", Outsider, false)]
    [TestCase("SELECT 1 FROM `MySharedCalendarSets`", Outsider, false)]
    // Schema DDL from migrations is not tenant access; reads and writes still are, also inside a batch.
    [TestCase("CREATE TABLE `SharedCalendarLinks` (`Id` int NOT NULL)", Outsider, false)]
    [TestCase("CREATE UNIQUE INDEX `IX_SharedCalendarLinks_Code` ON `SharedCalendarLinks` (`Code`)", Outsider, false)]
    [TestCase("INSERT INTO `__EFMigrationsHistory` (`MigrationId`) VALUES ('20261220_AddSharedCalendarLinks')", Outsider, false)]
    [TestCase("CREATE TABLE `SharedCalendarSets` (`Id` int NOT NULL); SELECT * FROM `SharedCalendarSets`;", Outsider, true)]
    [TestCase("CREATE TABLE `x` AS SELECT * FROM `SharedCalendarLinks`", Outsider, true)]
    [TestCase("/*!50000 SELECT * FROM `SharedCalendarLinks` */", Outsider, true)]
    public void IsOffence_FollowsTheRules(string sql, string testClass, bool expected) =>
        Assert.That(PartFiveTableGuard.IsOffence(sql, testClass), Is.EqualTo(expected));
}
