#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

/// <summary>
/// Pins <see cref="ControlReportsTableGuard"/>'s rules for the 4c tables. 4c's own fixtures (class name starting with
/// ComplianceStatusReport) are exempt. Part 3's baseline fixtures get only the bare whole-table read. Schema DDL and
/// migration history are exempt unless they name a 4c table. Everything else is reported, the switch-off baselines'
/// statements included. No database: the rules are a pure function of the statement and the fixture's name.
/// </summary>
[Parallelizable(ParallelScope.All)]
[TestFixture]
public class ControlReportsTableGuardTests
{
    private const string Ns = "BackendConfiguration.Pn.Integration.Test.ControlSets.";

    private static readonly string[] Tables =
        ["ControlReports", "ControlReportVersions", "ControlReportFiles", "ControlReportFileVersions"];

    // As Pomelo writes a Set<T>() enumeration: the column list, then a newline before FROM.
    private const string BareRead =
        "SELECT `c`.`Id`, `c`.`PropertyId`, `c`.`WorkflowState`\nFROM `ControlReports` AS `c`";

    [TestCase(Ns + "ControlSetsBaselineRecordingTests")]
    [TestCase(Ns + "ControlSetsBaselineCleanupTests")]
    [TestCase(Ns + "ControlSetsBaselineSetsTests")]
    public void TheBareWholeTableRead_FromAPartThreeBaseline_IsExempt(string testClass) =>
        Assert.That(ControlReportsTableGuard.IsOffence(BareRead, testClass), Is.False);

    [Test]
    public void TheBareWholeTableRead_OfEveryControlReportTable_IsExempt()
    {
        foreach (var table in Tables)
        {
            Assert.That(ControlReportsTableGuard.IsOffence($"SELECT `c`.`Id`\nFROM `{table}` AS `c`",
                Ns + "ControlSetsBaselineRecordingTests"), Is.False, table);
        }
    }

    [TestCase(BareRead + "\nWHERE `c`.`PropertyId` = @__p_0")]
    [TestCase("SELECT `c`.`Id`, `p`.`Name`\nFROM `ControlReports` AS `c`\nINNER JOIN `Properties` AS `p` ON `c`.`PropertyId` = `p`.`Id`")]
    [TestCase(BareRead + "\nLIMIT 1")]
    [TestCase(BareRead + "\nORDER BY `c`.`Id`")]
    [TestCase("SELECT (\n    SELECT COUNT(*)\n    FROM `Properties` AS `p`) AS `n`, `c`.`Id`\nFROM `ControlReports` AS `c`")]
    [TestCase(BareRead + ";\nSELECT `p`.`Id`\nFROM `Properties` AS `p`")]
    [TestCase("DELETE FROM `ControlReportFiles`\nWHERE `Id` = @p0")]
    [TestCase("UPDATE `ControlReportFiles` SET `LastCutOff` = @p0\nWHERE `Id` = @p1")]
    public void AnythingMoreThanTheBareRead_FromAPartThreeBaseline_IsReported(string sql) =>
        Assert.That(ControlReportsTableGuard.IsOffence(sql, Ns + "ControlSetsBaselineRecordingTests"), Is.True);

    [TestCase(Ns + "ControlReportsBaselineRecordingTests")]
    [TestCase(Ns + "StatusBaselineRecordingTests")]
    [TestCase("SomeTestsWithoutANamespace")]
    [TestCase(null)]
    public void AnyRead_FromAnyOtherFixture_IsReported(string? testClass)
    {
        Assert.That(ControlReportsTableGuard.IsOffence(BareRead, testClass), Is.True);
        Assert.That(ControlReportsTableGuard.IsOffence(BareRead + "\nWHERE `c`.`PropertyId` = @__p_0", testClass),
            Is.True);
    }

    [TestCase(Ns + "ComplianceStatusReportServiceTests")]
    [TestCase(Ns + "ComplianceStatusReportMonthlyUpdaterTests")]
    [TestCase("ComplianceStatusReportWithoutANamespace")]
    public void AnyStatement_FromAControlReportFixture_IsExempt(string testClass)
    {
        Assert.That(ControlReportsTableGuard.IsOffence(BareRead + "\nWHERE `c`.`PropertyId` = @__p_0", testClass),
            Is.False);
        Assert.That(ControlReportsTableGuard.IsOffence("DELETE FROM `ControlReportFiles`\nWHERE `Id` = @p0",
            testClass), Is.False);
    }

    [TestCase(Ns + "ComplianceStatusServiceTests")]
    [TestCase(Ns + "ComplianceStatusTests")]
    public void AFixtureNamedOnlyComplianceStatus_IsReported(string testClass) =>
        Assert.That(ControlReportsTableGuard.IsOffence(BareRead, testClass), Is.True);

    [Test]
    public void SchemaDdlWithoutASelect_IsExempt()
    {
        foreach (var table in Tables)
        {
            foreach (var ddl in new[]
                     {
                         $"CREATE TABLE `{table}` (\n    `Id` int NOT NULL AUTO_INCREMENT,\n    CONSTRAINT `PK_{table}` PRIMARY KEY (`Id`)\n) CHARACTER SET=utf8mb4;",
                         $"DROP TABLE `{table}`;",
                         $"ALTER TABLE `{table}` ADD CONSTRAINT `FK_{table}_x` FOREIGN KEY (`XId`) REFERENCES `X` (`Id`);",
                         $"CREATE INDEX `IX_{table}_PropertyId` ON `{table}` (`PropertyId`);"
                     })
            {
                Assert.That(ControlReportsTableGuard.IsOffence(ddl, Ns + "ControlReportsBaselineRecordingTests"),
                    Is.False, ddl);
            }
        }
    }

    [TestCase("INSERT INTO `Archive` (`Id`)\nSELECT `c`.`Id`\nFROM `ControlReports` AS `c`")]
    [TestCase("CREATE TABLE `Copy` AS SELECT `c`.`Id` FROM `ControlReports` AS `c`")]
    [TestCase("ALTER TABLE `ControlReports` ADD `X` int NULL;\nSELECT `c`.`Id` FROM `ControlReports` AS `c`")]
    public void DdlOrAnInsertWithASelect_IsReported(string sql) =>
        Assert.That(ControlReportsTableGuard.IsOffence(sql, Ns + "ControlReportsBaselineRecordingTests"), Is.True);

    [TestCase("INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`)\nVALUES ('20261220000000_AddControlReports', '11.0.0');")]
    [TestCase("SELECT `MigrationId`, `ProductVersion`\nFROM `__EFMigrationsHistory`\nORDER BY `MigrationId`;")]
    public void AMigrationHistoryStatement_NamingNoControlReportTable_IsExempt(string history) =>
        // Exempt alongside the migration's DDL in one command.
        Assert.That(ControlReportsTableGuard.IsOffence("DROP TABLE `ControlReports`;\n" + history,
            Ns + "ControlReportsBaselineRecordingTests"), Is.False);

    [Test]
    public void AMigrationHistoryStatement_NamingAControlReportTable_IsReported() =>
        Assert.That(ControlReportsTableGuard.IsOffence(
            "SELECT `c`.`Id`\nFROM `__EFMigrationsHistory` AS `h`\nINNER JOIN `ControlReports` AS `c` ON 1 = 1",
            Ns + "ControlReportsBaselineRecordingTests"), Is.True);
}
