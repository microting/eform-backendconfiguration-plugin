namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Infrastructure.Models.Report;
using BackendConfiguration.Pn.Services.BackendConfigurationReportService;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// A field removed from the form after rounds were answered (tenant 930, form 246: "Aflæsning" removed
/// in the visual editor) keeps its column in both old reports while a reported case has an answer in
/// it, at its place among the other fields. Without any answer it stays out, as before.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ReportRemovedFieldTests : FieldFrequencyTestBase
{
    private const string Removed = "Måleraflæsning";

    private Compliance _round1 = null!;
    private Compliance _round2 = null!;

    private async Task TwoRoundsAsync(bool answerRemovedField)
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(2));
        Assert.That(await CatchUpAsync(), Is.EqualTo(2));
        _round1 = await RoundAsync(Tue(1));
        _round2 = await RoundAsync(Tue(2));
        if (answerRemovedField)
        {
            await CompleteInAppAsync(_round1, ("Bemærkning", "Alt i orden"), (Removed, "7,2"),
                ("Initialer", "MM"));
            await CompleteInAppAsync(_round2, (Removed, "12,5"), ("Utæt", "checked"), ("Initialer", "MM"));
        }
        else
        {
            await CompleteInAppAsync(_round1, ("Bemærkning", "Alt i orden"), ("Initialer", "MM"));
            await CompleteInAppAsync(_round2, ("Utæt", "checked"), ("Initialer", "MM"));
        }

        var field = await MicrotingDbContext!.Fields.SingleAsync(x => x.Id == Fields[Removed]);
        await field.Delete(MicrotingDbContext);
    }

    private GenerateReportModel Request() => new()
    {
        DateFrom = Day(1, DayOfWeek.Monday), DateTo = Day(4, DayOfWeek.Sunday), TagIds = [HeadlineTagId]
    };

    private async Task<(List<KeyValuePair<int, string>> Headers, List<ReportEformItemModel> Items)> V1Async()
    {
        var v1 = await RequestAsync((IBackendConfigurationReportService x) =>
            x.GenerateReport(Request(), isDocx: false));
        Assert.That(v1.Success, Is.True, v1.Message);
        var table = v1.Model.Single(x => x.Items.Count > 0);
        return (table.ItemHeaders, table.Items);
    }

    private async Task<(List<KeyValuePair<int, string>> Headers, List<ReportEformItemModel> Items)> V2Async()
    {
        var v2 = await RequestAsync((IBackendConfigurationReportService x) =>
            x.GenerateReportV2(Request(), isDocx: false));
        Assert.That(v2.Success, Is.True, v2.Message);
        var table = v2.Model.SelectMany(x => x.GroupEform).Single();
        return (table.ItemHeaders, table.Items);
    }

    private void AssertRemovedFieldShown(List<KeyValuePair<int, string>> headers, List<ReportEformItemModel> items)
    {
        Assert.That(headers.Select(x => x.Key),
            Is.EqualTo(new[] { "Bemærkning", Removed, "Utæt", "Initialer" }.Select(x => Fields[x])),
            "the removed field's column, at its place by display index");
        Assert.That(headers[1].Value, Is.EqualTo(Removed));
        foreach (var item in items)
        {
            Assert.That(item.CaseFields, Has.Count.EqualTo(headers.Count), "a cell was added or lost");
        }

        var round1 = items.Single(x => x.MicrotingSdkCaseId == _round1.MicrotingSdkCaseId).CaseFields;
        var round2 = items.Single(x => x.MicrotingSdkCaseId == _round2.MicrotingSdkCaseId).CaseFields;
        Assert.That(round1[0].Value, Is.EqualTo("Alt i orden"));
        Assert.That(round1[1].Value, Is.EqualTo("7.2"));
        Assert.That(round1[3].Value, Is.EqualTo("MM"));
        Assert.That(round2[1].Value, Is.EqualTo("12.5"));
        Assert.That(round2[2].Value, Is.EqualTo("checked"));
        Assert.That(round2[3].Value, Is.EqualTo("MM"));
    }

    private void AssertRemovedFieldHidden(List<KeyValuePair<int, string>> headers, List<ReportEformItemModel> items)
    {
        Assert.That(headers.Select(x => x.Key),
            Is.EqualTo(new[] { "Bemærkning", "Utæt", "Initialer" }.Select(x => Fields[x])));
        foreach (var item in items)
        {
            Assert.That(item.CaseFields, Has.Count.EqualTo(headers.Count), "a cell was added or lost");
        }
    }

    [Test]
    public async Task ReportV2_RemovedFieldWithAnswers_KeepsItsColumn()
    {
        await TwoRoundsAsync(answerRemovedField: true);

        var (headers, items) = await V2Async();

        AssertRemovedFieldShown(headers, items);
    }

    [Test]
    public async Task ReportV1_RemovedFieldWithAnswers_KeepsItsColumn()
    {
        await TwoRoundsAsync(answerRemovedField: true);

        var (headers, items) = await V1Async();

        AssertRemovedFieldShown(headers, items);
    }

    [Test]
    public async Task ReportV2_RemovedFieldWithoutAnswers_IsNotShown()
    {
        await TwoRoundsAsync(answerRemovedField: false);

        var (headers, items) = await V2Async();

        AssertRemovedFieldHidden(headers, items);
    }

    [Test]
    public async Task ReportV1_RemovedFieldWithoutAnswers_IsNotShown()
    {
        await TwoRoundsAsync(answerRemovedField: false);

        var (headers, items) = await V1Async();

        AssertRemovedFieldHidden(headers, items);
    }

    /// <summary>
    /// The SDK reads the children of a live field group whatever their state, so a removed child is among
    /// the form's fields already: it keeps its one column and gets no second one.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Report_RemovedChildOfLiveFieldGroup_HasOneColumn(bool v2)
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(2), RequiredField.InAGroup);
        Assert.That(await CatchUpAsync(), Is.EqualTo(2));
        _round1 = await RoundAsync(Tue(1));
        await CompleteInAppAsync(_round1, (Removed, "7,2"), ("Initialer", "MM"));
        var child = await MicrotingDbContext!.Fields.SingleAsync(x => x.Id == Fields["Initialer"]);
        Assert.That(child.ParentFieldId, Is.EqualTo(Fields["Underskrift"]));
        await child.Delete(MicrotingDbContext);

        var (headers, items) = v2 ? await V2Async() : await V1Async();

        Assert.That(headers.Count(x => x.Key == Fields["Initialer"]), Is.EqualTo(1), "one column for the child");
        var item = items.Single(x => x.MicrotingSdkCaseId == _round1.MicrotingSdkCaseId);
        Assert.That(item.CaseFields, Has.Count.EqualTo(headers.Count), "a cell was added or lost");
        Assert.That(item.CaseFields[headers.FindIndex(x => x.Key == Fields["Initialer"])].Value, Is.EqualTo("MM"));
        Assert.That(item.CaseFields[headers.FindIndex(x => x.Key == Fields[Removed])].Value, Is.EqualTo("7.2"));
    }
}
