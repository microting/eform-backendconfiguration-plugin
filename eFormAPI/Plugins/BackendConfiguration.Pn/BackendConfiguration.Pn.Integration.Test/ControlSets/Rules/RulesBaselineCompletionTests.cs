#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

/// <summary>
/// Part 4b's rule run on a completion where it must change nothing: the module off (never set, or turned off) for a
/// control-template form, and the module on for an ordinary form. The old app's completion Task 0 recorded
/// (TestData/RulesBaseline) gives the same response and the same rows, with the rule run in place. Checked by
/// <see cref="PartFourTableGuard"/>: no part 4 table is read or written.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class RulesBaselineCompletionTests : ControlFollowUpTestBase
{
    private const string Folder = "RulesBaseline";

    [TestCase(false)]
    [TestCase(true)]
    public async Task SwitchOff_TemplateForm_RowsAndResponseEqualRecording(bool turnedOff)
    {
        var (_, day, template, _) = await SeedRulesBaselineAsync();
        if (turnedOff) await SwitchOffAsync();

        var response = await (await EventsSutAsync(SiteId)).CompleteEvent(RecordedOldAppCompletion(day, template),
            new AdhocCallContext());

        await RecordAsync(await RecordedCompletionJsonAsync(response, template), Folder,
            "CompleteEvent_OldApp_template");
    }

    [Test]
    public async Task SwitchOn_OrdinaryForm_RowsAndResponseEqualRecording()
    {
        var (_, day, _, ordinary) = await SeedRulesBaselineAsync();
        await SwitchOnAsync();

        var response = await (await EventsSutAsync(SiteId)).CompleteEvent(RecordedOldAppCompletion(day, ordinary),
            new AdhocCallContext());

        await RecordAsync(await RecordedCompletionJsonAsync(response, ordinary), Folder,
            "CompleteEvent_OldApp_ordinary");
    }
}
