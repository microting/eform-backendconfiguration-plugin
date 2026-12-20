namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

/// <summary>
/// Pins <see cref="PartFourTableGuard"/>'s one exemption for part 3's baseline fixtures: their row diff reads every
/// table of the model whole, and only that bare read of a part 4 table is let through. Anything more on a part 4
/// table, from those fixtures or from part 4's own switch-off baselines, is still reported. No database: the rules
/// are a pure function of the statement and the fixture's name.
/// </summary>
[Parallelizable(ParallelScope.All)]
[TestFixture]
public class PartFourSnapshotExemptionTests
{
    private const string Ns = "BackendConfiguration.Pn.Integration.Test.ControlSets.";

    // As Pomelo writes a Set<T>() enumeration: the column list, then a newline before FROM.
    private const string BareRead =
        "SELECT `c`.`Id`, `c`.`Action`, `c`.`PropertyId`, `c`.`WorkflowState`\nFROM `ControlRuleHits` AS `c`";

    [TestCase(Ns + "ControlSetsBaselineRecordingTests")]
    [TestCase(Ns + "ControlSetsBaselineCleanupTests")]
    [TestCase(Ns + "ControlSetsBaselineSetsTests")]
    public void TheBareWholeTableRead_FromAPartThreeBaseline_IsExempt(string testClass) =>
        Assert.That(PartFourTableGuard.IsOffence(BareRead, testClass), Is.False);

    [Test]
    public void TheBareWholeTableRead_OfEveryPartFourTable_IsExempt()
    {
        foreach (var table in new[]
                 {
                     "ControlRuleHits", "ControlRuleHitVersions", "ControlOfficeRegistrations",
                     "ControlOfficeRegistrationVersions",
                 })
        {
            Assert.That(PartFourTableGuard.IsOffence($"SELECT `c`.`Id`\nFROM `{table}` AS `c`",
                Ns + "ControlSetsBaselineRecordingTests"), Is.False, table);
        }
    }

    [TestCase(BareRead + "\nWHERE `c`.`PropertyId` = @__p_0")]
    [TestCase("SELECT `c`.`Id`, `p`.`Name`\nFROM `ControlRuleHits` AS `c`\nINNER JOIN `Properties` AS `p` ON `c`.`PropertyId` = `p`.`Id`")]
    [TestCase(BareRead + "\nLIMIT 1")]
    [TestCase(BareRead + "\nORDER BY `c`.`Id`")]
    [TestCase("SELECT (\n    SELECT COUNT(*)\n    FROM `Properties` AS `p`) AS `n`, `c`.`Id`\nFROM `ControlRuleHits` AS `c`")]
    [TestCase(BareRead + ";\nSELECT `p`.`Id`\nFROM `Properties` AS `p`")]
    [TestCase("DELETE FROM `ControlRuleHits`\nWHERE `Id` = @p0")]
    [TestCase("UPDATE `ControlRuleHits` SET `Text` = @p0\nWHERE `Id` = @p1")]
    public void AnythingMoreThanTheBareRead_FromAPartThreeBaseline_IsReported(string sql) =>
        Assert.That(PartFourTableGuard.IsOffence(sql, Ns + "ControlSetsBaselineRecordingTests"), Is.True);

    [TestCase(Ns + "StatusBaselineRecordingTests")]
    [TestCase(Ns + "StatusBaselineRoutesTests")]
    [TestCase("BackendConfiguration.Pn.Integration.Test.SomeOtherTests")]
    public void TheBareWholeTableRead_FromAnyOtherFixture_IsReported(string testClass) =>
        Assert.That(PartFourTableGuard.IsOffence(BareRead, testClass), Is.True);
}
