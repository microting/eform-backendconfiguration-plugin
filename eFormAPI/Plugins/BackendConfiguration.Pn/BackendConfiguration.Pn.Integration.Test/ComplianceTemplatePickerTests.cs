#nullable enable
namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Infrastructure.Models.Report;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationReportService;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformAngularFrontendBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// A tenant with the compliance module on: two template forms (one locked) made by the form writer, and two
/// ordinary forms, the task's "Vandform" (answered in w1) and a form nobody uses. Template forms carry the
/// "Compliance (ny)" tag, and the plugin's own form lists leave them out. A form with answers is made a template's
/// form inside a test (a ControlTemplate row pointing at the task's form), so a list that would show it is proven
/// to leave it out.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceTemplatePickerTests : FieldFrequencyTestBase
{
    /// <summary>Every form list of this plugin (the pull request lists them).</summary>
    internal static readonly string[] Pickers =
        ["report eforms", "report eforms v2", "compliance report eform-columns"];

    // eFormAPI.Web.Hosting.Enums.PluginStatus.Enabled lives in the host, which the tests cannot reference.
    private const int Enabled = 2;

    private IEFormCoreService _coreHelper = null!;
    private int _unusedFormId;
    private int[] _templateFormIds = [];

    [SetUp]
    public async Task SwitchedOnWithTwoTemplates()
    {
        await ComplianceTemplateTestKit.CleanAsync(BackendConfigurationPnDbContext!);
        await DeleteTheTagAsync();
        await BackendConfigurationPnDbContext!.PluginConfigurationValues
            .Where(x => x.Name == ComplianceModuleSwitch.SettingName).ExecuteDeleteAsync();
        if (!await BaseDbContext.EformPlugins.AnyAsync(x => x.PluginId == EformBackendConfigurationPlugin.Id))
        {
            BaseDbContext.EformPlugins.Add(new EformPlugin
            {
                PluginId = EformBackendConfigurationPlugin.Id, ConnectionString = "test", Status = Enabled
            });
            await BaseDbContext.SaveChangesAsync();
        }

        var core = await GetCore();
        _coreHelper = Substitute.For<IEFormCoreService>();
        _coreHelper.GetCore().Returns(Task.FromResult(core));

        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        Assert.That(await CatchUpAsync(), Is.EqualTo(3));
        await CompleteInAppAsync(await RoundAsync(Tue(1)), ("Initialer", "MM"));
        _unusedFormId = await CreateOrdinaryFormAsync("Ubrugt skema");

        await SwitchAsync(true);
        _templateFormIds = [await CreateTemplateAsync("Brandslukker", locked: false),
            await CreateTemplateAsync("Gyllebeholder", locked: true)];
    }

    [Test]
    public async Task TemplateForms_CarryTheComplianceNyTag()
    {
        var tagId = await MicrotingDbContext!.Tags.AsNoTracking()
            .Where(x => x.Name == ComplianceTemplateTag.Name && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.Id).SingleAsync();
        foreach (var formId in _templateFormIds)
        {
            Assert.That(await LiveTagIdsAsync(formId), Is.EqualTo(new[] { tagId }), $"template form {formId}");
        }

        Assert.That(await LiveTagIdsAsync(FormId), Is.Empty, "the task's ordinary form");
        Assert.That(await LiveTagIdsAsync(_unusedFormId), Is.Empty, "the unused ordinary form");
        var pages = await MicrotingDbContext.CheckLists.AsNoTracking()
            .Where(x => x.ParentId != null && _templateFormIds.Contains(x.ParentId.Value)).Select(x => x.Id)
            .ToListAsync();
        Assert.That(await MicrotingDbContext.Taggings.CountAsync(x => pages.Contains(x.CheckListId!.Value)),
            Is.Zero, "only the parent form is tagged, as the host tags forms");
    }

    [Test]
    public async Task TurningOn_CreatesTheTagOnce()
    {
        await DeleteTheTagAsync();
        await SwitchAsync(true);
        var created = await TagRowsAsync();
        Assert.That(created, Has.Count.EqualTo(1), "switch-on creates the tag");
        Assert.That(created[0].WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));

        await SwitchAsync(false);
        Assert.That(await TagRowsAsync(), Has.Count.EqualTo(1), "switch-off leaves the tag");
        await SwitchAsync(true);
        var again = await TagRowsAsync();
        Assert.That(again.Select(x => (x.Id, x.WorkflowState)),
            Is.EqualTo(new[] { (created[0].Id, Constants.WorkflowStates.Created) }), "on, off, on: one Tag row");
    }

    [Test]
    public async Task TurningOn_RevivesARemovedTag()
    {
        var before = (await TagRowsAsync()).Single();
        await MicrotingDbContext!.Tags.Where(x => x.Id == before.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));

        await SwitchAsync(true);

        Assert.That((await TagRowsAsync()).Select(x => (x.Id, x.WorkflowState)),
            Is.EqualTo(new[] { (before.Id, Constants.WorkflowStates.Created) }));
    }

    [Test]
    public async Task NewTemplate_AfterTheTagWasRemoved_RevivesAndUsesIt()
    {
        var before = (await TagRowsAsync()).Single();
        await MicrotingDbContext!.Tags.Where(x => x.Id == before.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));

        var formId = await CreateTemplateAsync("Nødbelysning", locked: false);

        Assert.That((await TagRowsAsync()).Select(x => (x.Id, x.WorkflowState)),
            Is.EqualTo(new[] { (before.Id, Constants.WorkflowStates.Created) }));
        Assert.That(await LiveTagIdsAsync(formId), Is.EqualTo(new[] { before.Id }));
    }

    [TestCaseSource(nameof(Pickers))]
    public async Task Pickers_LeaveOutTemplateForms(string picker)
    {
        var listed = await PickedFormIdsAsync(picker);
        Assert.That(listed, Does.Contain(FormId), "control: the answered ordinary form is listed beside the templates");
        Assert.That(listed, Has.No.AnyOf(_templateFormIds));

        await MakeTheTaskFormATemplateFormAsync();

        Assert.That(await PickedFormIdsAsync(picker), Does.Not.Contain(FormId));
    }

    /// <summary>Review Focus 4: off after templates were built, then on again.</summary>
    [TestCaseSource(nameof(Pickers))]
    public async Task Pickers_AfterSwitchOff_StillLeaveOutTemplateForms(string picker)
    {
        await MakeTheTaskFormATemplateFormAsync();

        await SwitchAsync(false);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await ComplianceModuleSwitch.IsEnabledAsync(db), Is.False, "arrange: the module is off");
        }

        Assert.That(await PickedFormIdsAsync(picker), Does.Not.Contain(FormId), "off");

        await SwitchAsync(true);
        Assert.That(await PickedFormIdsAsync(picker), Does.Not.Contain(FormId), "on again");
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The form ids a list offers, with the request a user sends for weeks 1-4.</summary>
    private async Task<int[]> PickedFormIdsAsync(string picker)
    {
        switch (picker)
        {
            case "report eforms":
            {
                var result = await RequestAsync((IBackendConfigurationReportService x) =>
                    x.GenerateReport(OldReportRequest(), isDocx: false));
                Assert.That(result.Success, Is.True, result.Message);
                return result.Model.Select(x => x.CheckListId).ToArray();
            }
            case "report eforms v2":
            {
                var result = await RequestAsync((IBackendConfigurationReportService x) =>
                    x.GenerateReportV2(OldReportRequest(), isDocx: false));
                // The report's own answer when it has no group left: an empty list, not an error.
                var noData = await RequestAsync((IBackendConfigurationLocalizationService x) =>
                    Task.FromResult(x.GetString("NoDataInSelectedPeriod")));
                if (!result.Success && result.Message == noData)
                {
                    return [];
                }

                Assert.That(result.Success, Is.True, result.Message);
                return result.Model.SelectMany(x => x.GroupEform).Select(x => x.CheckListId).ToArray();
            }
            case "compliance report eform-columns":
            {
                var result = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
                    x.EformColumns(ReportRequest("all")));
                Assert.That(result.Success, Is.True, result.Message);
                return result.Model.SelectMany(x => x.Templates)
                    .SelectMany(t => t.Cases.Select(c => c.CheckListId ?? 0).Append(t.CheckListId)).ToArray();
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(picker), picker, null);
        }
    }

    /// <summary>The old report's request, as FieldFrequencyReportBaselineTests sends it.</summary>
    private GenerateReportModel OldReportRequest() => new()
    {
        DateFrom = Day(1, DayOfWeek.Monday), DateTo = Day(4, DayOfWeek.Sunday), TagIds = [HeadlineTagId]
    };

    private async Task SwitchAsync(bool on)
    {
        await using var pn = CreateFreshBackendConfigurationDbContext();
        await using var baseDb = CreateFreshBaseDbContext();
        var result = await new ComplianceModuleSwitchService(pn, baseDb,
            [new ComplianceTagActivationStep(_coreHelper)]).SetAsync(on);
        Assert.That(result.Success, Is.True, result.Message);
    }

    private async Task<int> CreateTemplateAsync(string name, bool locked)
    {
        await using var sdk = (await _coreHelper.GetCore()).DbContextHelper.GetDbContext();
        var danishId = await sdk.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id).SingleAsync();
        var formId = await new ComplianceFormWriter().CreateFormAsync(sdk,
            new ComplianceFormSpec([new ComplianceTextModel { LanguageId = danishId, Name = name }]), locked,
            CancellationToken.None);
        await new ControlTemplate
        {
            CheckListId = formId, Type = ControlTemplateType.ScheduledControl, IsLocked = locked,
            SourceKey = locked ? $"test-{name}" : null
        }.Create(BackendConfigurationPnDbContext!);
        return formId;
    }

    private async Task<int> CreateOrdinaryFormAsync(string name)
    {
        var sdk = MicrotingDbContext!;
        var form = new CheckList { DisplayIndex = 0, Repeated = 1 };
        await form.Create(sdk);
        var danishId = await sdk.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id).SingleAsync();
        await new CheckListTranslation { CheckListId = form.Id, LanguageId = danishId, Text = name }.Create(sdk);
        return form.Id;
    }

    /// <summary>A removed ControlTemplate row: the exclusion reads rows in any state.</summary>
    private async Task MakeTheTaskFormATemplateFormAsync()
    {
        var template = new ControlTemplate { CheckListId = FormId, Type = ControlTemplateType.ScheduledControl };
        await template.Create(BackendConfigurationPnDbContext!);
        await template.Delete(BackendConfigurationPnDbContext!);
    }

    private async Task<List<Tag>> TagRowsAsync()
    {
        await using var sdk = (await _coreHelper.GetCore()).DbContextHelper.GetDbContext();
        return await sdk.Tags.AsNoTracking().Where(x => x.Name == ComplianceTemplateTag.Name).ToListAsync();
    }

    private async Task<int[]> LiveTagIdsAsync(int formId) =>
        (await MicrotingDbContext!.Taggings.AsNoTracking()
            .Where(x => x.CheckListId == formId && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.TagId!.Value).ToListAsync()).ToArray();

    private async Task DeleteTheTagAsync()
    {
        var sdk = MicrotingDbContext!;
        var ids = await sdk.Tags.Where(x => x.Name == ComplianceTemplateTag.Name).Select(x => x.Id).ToListAsync();
        await sdk.Taggings.Where(x => x.TagId != null && ids.Contains(x.TagId.Value)).ExecuteDeleteAsync();
        await sdk.Tags.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync();
    }
}
