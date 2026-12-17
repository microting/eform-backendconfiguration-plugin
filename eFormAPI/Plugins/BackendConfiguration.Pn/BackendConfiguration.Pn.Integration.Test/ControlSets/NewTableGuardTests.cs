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
    public void IsOffence_FollowsTheRules(string sql, string testClass, bool expected) =>
        Assert.That(NewTableGuard.IsOffence(sql, testClass), Is.EqualTo(expected));
}
