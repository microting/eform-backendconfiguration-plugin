#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.Report;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.BackendConfigurationReportService;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// The plugin's report pickers (the old report's form list and the Rapport answer columns) leave a template form out,
/// except while a control of the property still has a task made from it. The form of the weekly task of the tenant is
/// registered as a template here, and its answered round decides what the report offers.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlReportPickerTests : ControlSetsServiceTestBase
{
    [SetUp]
    public async Task AnsweredRound()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await CatchUpAsync();
        await CompleteInAppAsync(await RoundAsync(Tue(1)), ("Bemærkning", "Alt i orden"), ("Måleraflæsning", "12,5"),
            ("Initialer", "MM"));
    }

    private async Task<(List<int> OldReport, int Columns)> ReportsAsync()
    {
        var oldReport = await RequestAsync((IBackendConfigurationReportService x) => x.GenerateReport(
            new GenerateReportModel
            {
                DateFrom = Day(1, DayOfWeek.Monday), DateTo = Day(4, DayOfWeek.Sunday), TagIds = [HeadlineTagId]
            }, isDocx: false));
        var columns = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
            x.EformColumns(ReportRequest("all")));
        Assert.That(oldReport.Success, Is.True, oldReport.Message);
        Assert.That(columns.Success, Is.True, columns.Message);
        return (oldReport.Model.Select(x => x.CheckListId).ToList(), columns.Model.Sum(x => x.Templates.Count));
    }

    /// <summary>The weekly task's form becomes a template, as a rollout's tasks have one.</summary>
    private async Task<int> RegisterFormAsTemplateAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var template = new ControlTemplate { CheckListId = FormId, Type = ControlTemplateType.ScheduledControl };
        await template.Create(db);
        return template.Id;
    }

    /// <summary>A control of the registered template whose task is the weekly task.</summary>
    private async Task<ControlTaskLink> LinkTaskAsync(int templateId, ControlState state)
    {
        var link = await LinkAsync(templateId, state);
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlTaskLinks.Where(x => x.Id == link.Id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.WrittenCheckListId, FormId).SetProperty(x => x.AreaRulePlanningId, TaskId)
            .SetProperty(x => x.ItemPlanningId, PlanningId));
        return link;
    }

    [Test]
    public async Task ReportPickers_OfferTheFormOfAnOrdinaryTask()
    {
        var (oldReport, columns) = await ReportsAsync();

        Assert.That(oldReport, Does.Contain(FormId));
        Assert.That(columns, Is.EqualTo(1));
    }

    [Test]
    public async Task ReportPickers_IncludeTemplateFormOfLiveControl()
    {
        var templateId = await RegisterFormAsTemplateAsync();
        await LinkTaskAsync(templateId, ControlState.Running);

        var (oldReport, columns) = await ReportsAsync();

        Assert.That(oldReport, Does.Contain(FormId));
        Assert.That(columns, Is.EqualTo(1));
    }

    [Test]
    public async Task ReportPickers_LeaveOutTemplateFormWithoutControl()
    {
        await RegisterFormAsTemplateAsync();

        var (oldReport, columns) = await ReportsAsync();

        Assert.That(oldReport, Does.Not.Contain(FormId));
        Assert.That(columns, Is.Zero);
    }

    [Test]
    public async Task ReportPickers_ClosedControlStillIncluded()
    {
        var templateId = await RegisterFormAsTemplateAsync();
        await LinkTaskAsync(templateId, ControlState.Closed);

        var (oldReport, columns) = await ReportsAsync();

        Assert.That(oldReport, Does.Contain(FormId));
        Assert.That(columns, Is.EqualTo(1));
    }

    [Test]
    public async Task ReportPickers_RemovedLinkDoesNotCount()
    {
        var templateId = await RegisterFormAsTemplateAsync();
        var link = await LinkTaskAsync(templateId, ControlState.Running);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTaskLinks.Where(x => x.Id == link.Id).ExecuteUpdateAsync(s =>
                s.SetProperty(x => x.WorkflowState, Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Removed));
        }

        var (oldReport, columns) = await ReportsAsync();

        Assert.That(oldReport, Does.Not.Contain(FormId));
        Assert.That(columns, Is.Zero);
    }

    [Test]
    public async Task ReportPickers_LinkWithoutTask_DoesNotCount()
    {
        var templateId = await RegisterFormAsTemplateAsync();
        var link = await LinkTaskAsync(templateId, ControlState.Running);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTaskLinks.Where(x => x.Id == link.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AreaRulePlanningId, 0));
        }

        var (oldReport, columns) = await ReportsAsync();

        Assert.That(oldReport, Does.Not.Contain(FormId));
        Assert.That(columns, Is.Zero);
    }
}
