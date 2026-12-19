namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Runtime.CompilerServices;

/// <summary>
/// Every recording that part 3's baseline tests compare with must exist: a renamed test case or a deleted file
/// fails here and in the test itself, instead of passing without a comparison.
/// </summary>
[TestFixture]
public class RecordingFilesTests
{
    private static readonly string[] Baseline =
    [
        "NavigationMenu", "ReportPickers", "PropertyDeleteRowDiff", "WorkerTags_null", "WorkerTags_p1",
        .. new[] { "CalendarGetTasksForWeek", "CalendarIndex", "TaskWizardIndex", "CompliancesIndex" }
            .SelectMany(x => new[] { "p1", "p2", "p3" }.Select(p => $"{x}_{p}"))
    ];

    private static readonly string[] Wizard =
        ["sites", "teamOnly", "inactive", "monthly", "yearly", "folderMissing", "throws"];

    private static string ThisFile([CallerFilePath] string file = "") => file;

    [Test]
    public void EveryExpectedRecordingExists()
    {
        var data = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(ThisFile()))!, "TestData");
        var missing = Baseline.Select(x => Path.Combine(data, "ControlSetsBaseline", $"{x}.json"))
            .Concat(Wizard.Select(x => Path.Combine(data, "WizardCreate", $"{x}.json")))
            .Where(x => !File.Exists(x)).Select(Path.GetFileName).ToList();

        Assert.That(missing, Is.Empty);
        Assert.That(Baseline.Length + Wizard.Length, Is.EqualTo(24));
    }
}
