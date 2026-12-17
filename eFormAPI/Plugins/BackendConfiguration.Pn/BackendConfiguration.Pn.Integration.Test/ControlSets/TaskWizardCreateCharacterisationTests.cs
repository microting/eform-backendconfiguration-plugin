namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.Json.Nodes;
using BackendConfiguration.Pn.Infrastructure.Enums;
using BackendConfiguration.Pn.Infrastructure.Models.TaskWizard;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Abstractions;

/// <summary>
/// Records every row the task wizard's CreateTask writes today, for five tasks and two failures, before any part 3
/// code exists: part 3 lets a control be created through this call, and a tenant that does not use controls must keep
/// getting exactly these rows. A failure here means CreateTask moved; do not change an expected file unless the move
/// is intended. The dates are fixed, so the files do not depend on the day the test runs.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class TaskWizardCreateCharacterisationTests : ControlSetsTestBase
{
    private bool _coreFails;

    /// <summary>The wizard's SDK access, which a test can make fail.</summary>
    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddSingleton<IEFormCoreService>(new SwitchableCore(this));
    }

    [TestCase("sites", true)]
    [TestCase("teamOnly", true)]
    [TestCase("inactive", true)]
    [TestCase("monthly", true)]
    [TestCase("yearly", true)]
    [TestCase("folderMissing", false)]
    [TestCase("throws", false)]
    public async Task CreateTask_WritesTheRecordedRows(string input, bool succeeds)
    {
        var propertyId = await SeedPropertyAsync("Skriveren");
        var second = await SeedSiteAsync("Anna Medarbejder", propertyId);
        var form = await CreateFormAsync("Skema", "Note");
        var danish = await MicrotingDbContext!.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id).SingleAsync();
        var model = new TaskWizardCreateModel
        {
            PropertyId = propertyId, FolderId = FolderOf(propertyId), EformId = form,
            Translates = [new CommonTranslationsModel { LanguageId = danish, Name = "Kontrol af skema", Description = "Se skemaet" }],
            StartDate = new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), RepeatType = RepeatType.Week, RepeatEvery = 1,
            Status = TaskWizardStatuses.Active, Sites = [SiteId, second], ComplianceEnabled = true
        };
        switch (input)
        {
            case "teamOnly":
                model.Sites = [];
                model.HasWorkerTags = true;
                break;
            case "inactive":
                model.Status = TaskWizardStatuses.NotActive;
                break;
            case "monthly":
                model.RepeatType = RepeatType.Month;
                model.RepeatEvery = 3;
                model.StartDate = new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc);
                break;
            case "yearly":
                model.RepeatType = RepeatType.Year;
                model.StartDate = new DateTime(2026, 2, 10, 0, 0, 0, DateTimeKind.Utc);
                break;
            case "folderMissing":
                model.FolderId = null;
                break;
            case "throws":
                _coreFails = true;
                break;
        }

        var result = await RequestAsync((IBackendConfigurationTaskWizardService x) => x.CreateTask(model));
        _coreFails = false;

        Assert.That(result.Success, Is.EqualTo(succeeds), result.Message);
        await using var pn = CreateFreshBackendConfigurationDbContext();
        await using var ip = CreateFreshItemsPlanningDbContext();
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var snapshot = new JsonObject
        {
            ["Result"] = new JsonObject { ["Success"] = result.Success, ["Message"] = result.Message },
            ["Rows"] = JsonNode.Parse(await WizardRowSnapshot.TakeAsync(pn, ip, sdk, propertyId))
        };
        await ControlSetsRecording.AssertTextAsync(snapshot.ToJsonString(RowWriter.Options) + "\n", "WizardCreate", input);
    }

    private sealed class SwitchableCore(TaskWizardCreateCharacterisationTests test) : IEFormCoreService
    {
        public async Task<eFormCore.Core> GetCore() =>
            test._coreFails ? throw new InvalidOperationException("The SDK is down.") : await test.SdkAsync();

        public void LogEvent(string appendText) { }
        public void LogException(string appendText) { }
    }
}
