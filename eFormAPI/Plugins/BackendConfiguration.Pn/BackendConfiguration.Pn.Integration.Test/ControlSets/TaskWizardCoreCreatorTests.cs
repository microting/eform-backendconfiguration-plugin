namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.Json;
using BackendConfiguration.Pn.Infrastructure.Enums;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.TaskList;
using BackendConfiguration.Pn.Infrastructure.Models.TaskWizard;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskListService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.CalendarOccurrenceRetraction;
using BackendConfiguration.Pn.Services.CalendarPastSeriesBackfill;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using NSubstitute;

/// <summary>
/// The wizard's create body behind <see cref="ITaskWizardCoreCreator"/>: it answers what CreateTask answers and also
/// the id of the AreaRulePlanning it wrote (0 on failure), and the task list's update model is reachable through
/// <see cref="IControlTaskUpdateModelSource"/> unchanged.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class TaskWizardCoreCreatorTests : ControlSetsTestBase
{
    private bool _coreFails;

    /// <summary>The two interfaces as the plugin registers them, and SDK access a test can make fail.</summary>
    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddSingleton<IEFormCoreService>(new SwitchableCore(this));
        services.AddTransient<ITaskWizardCoreCreator>(sp =>
            (BackendConfigurationTaskWizardService)sp.GetRequiredService<IBackendConfigurationTaskWizardService>());
        services.AddTransient<IControlTaskUpdateModelSource>(sp =>
            (BackendConfigurationTaskListService)sp.GetRequiredService<IBackendConfigurationTaskListService>());
    }

    [Test]
    public async Task CreateTaskCore_ReturnsTheIdOfTheRowItCreated()
    {
        var propertyId = await SeedPropertyAsync("Kernen");
        var model = await ModelAsync(propertyId, "Kontrol af skema");
        var before = await AreaRulePlanningIdsAsync();

        var (result, id) = await RequestAsync((ITaskWizardCoreCreator x) => x.CreateTaskCoreAsync(model));

        Assert.That(result.Success, Is.True, result.Message);
        var created = (await AreaRulePlanningIdsAsync()).Except(before).ToList();
        Assert.That(created, Is.EqualTo(new[] { id }));
    }

    [Test]
    public async Task CreateTaskCore_FolderMissing_ReturnsFalseAndZero()
    {
        var propertyId = await SeedPropertyAsync("Mappeløs");
        var model = await ModelAsync(propertyId, "Kontrol af skema");
        model.FolderId = null;
        var before = await AreaRulePlanningIdsAsync();

        var (result, id) = await RequestAsync((ITaskWizardCoreCreator x) => x.CreateTaskCoreAsync(model));
        var wizard = await RequestAsync((IBackendConfigurationTaskWizardService x) => x.CreateTask(model));

        Assert.That(result.Success, Is.False);
        Assert.That(id, Is.Zero);
        Assert.That(result.Message, Is.EqualTo(wizard.Message));
        Assert.That(wizard.Success, Is.False);
        Assert.That(await AreaRulePlanningIdsAsync(), Is.EquivalentTo(before));
    }

    [Test]
    public async Task CreateTaskCore_Throws_ReturnsFalseAndZero_LikeCreateTask()
    {
        var propertyId = await SeedPropertyAsync("Nedbrud");
        var model = await ModelAsync(propertyId, "Kontrol af skema");
        var before = await AreaRulePlanningIdsAsync();

        _coreFails = true;
        (OperationResult Result, int AreaRulePlanningId) core;
        OperationResult wizard;
        try
        {
            core = await RequestAsync((ITaskWizardCoreCreator x) => x.CreateTaskCoreAsync(model));
            wizard = await RequestAsync((IBackendConfigurationTaskWizardService x) => x.CreateTask(model));
        }
        finally
        {
            _coreFails = false;
        }

        Assert.That(core.Result.Success, Is.False);
        Assert.That(core.AreaRulePlanningId, Is.Zero);
        Assert.That(wizard.Success, Is.False);
        Assert.That(core.Result.Message, Is.EqualTo(wizard.Message));
        Assert.That(await AreaRulePlanningIdsAsync(), Is.EquivalentTo(before));
    }

    [Test]
    public async Task CreateTaskCore_FiftyParallelOnOneFormAndProperty_FiftyDistinctIds()
    {
        var propertyId = await SeedPropertyAsync("Mange");
        var form = await CreateFormAsync("Fælles skema", "Note");
        var models = new List<TaskWizardCreateModel>();
        for (var i = 0; i < 50; i++)
        {
            models.Add(await ModelAsync(propertyId, $"Kontrol {i:00}", form));
        }

        var results = await Task.WhenAll(models.Select(model =>
            RequestAsync((ITaskWizardCoreCreator x) => x.CreateTaskCoreAsync(model))));

        Assert.That(results.Select(x => x.Result.Success), Is.All.True,
            string.Join("; ", results.Where(x => !x.Result.Success).Select(x => x.Result.Message)));
        var ids = results.Select(x => x.AreaRulePlanningId).ToList();
        Assert.That(ids, Is.Unique);
        Assert.That(ids, Has.None.EqualTo(0));

        await using var db = CreateFreshBackendConfigurationDbContext();
        var rows = await db.AreaRulePlannings.Where(x => ids.Contains(x.Id))
            .Select(x => new
            {
                x.Id, x.AreaRuleId,
                Name = db.AreaRuleTranslations.Where(t => t.AreaRuleId == x.AreaRuleId).Select(t => t.Name).Single()
            })
            .ToListAsync();
        Assert.That(rows, Has.Count.EqualTo(50));
        Assert.That(rows.Select(x => x.AreaRuleId), Is.Unique);
        for (var i = 0; i < 50; i++)
        {
            Assert.That(rows.Single(x => x.Id == ids[i]).Name, Is.EqualTo($"Kontrol {i:00}"));
        }
    }

    [Test]
    public async Task UpdateModelSource_EqualsTaskListBuildUpdateModel()
    {
        var propertyId = await SeedPropertyAsync("Opdatering");
        var model = await ModelAsync(propertyId, "Kontrol af skema");
        var (created, id) = await RequestAsync((ITaskWizardCoreCreator x) => x.CreateTaskCoreAsync(model));
        Assert.That(created.Success, Is.True, created.Message);

        var fromSource = await RequestAsync((IControlTaskUpdateModelSource x) => x.BuildUpdateModelAsync(id));

        // SetStatus to the status the task already has: the model it hands the calendar is BuildUpdateModel's own.
        string? sent = null;
        var calendar = Substitute.For<IBackendConfigurationCalendarService>();
        calendar.UpdateTask(Arg.Do<CalendarTaskUpdateRequestModel>(x => sent = JsonSerializer.Serialize(x)))
            .Returns(new OperationResult(true));
        var setStatus = await RequestAsync((IServiceProvider sp) => new BackendConfigurationTaskListService(
                sp.GetRequiredService<IBackendConfigurationLocalizationService>(),
                sp.GetRequiredService<IUserService>(),
                sp.GetRequiredService<BackendConfigurationPnDbContext>(),
                sp.GetRequiredService<ItemsPlanningPnDbContext>(),
                calendar,
                sp.GetRequiredService<IBackendConfigurationTaskWizardService>(),
                sp.GetRequiredService<ICalendarOccurrenceRetractionService>(),
                sp.GetRequiredService<ICalendarPastSeriesBackfillService>(),
                sp.GetRequiredService<ILogger<BackendConfigurationTaskListService>>())
            .SetStatus(new TaskListBatchStatusModel { TaskIds = [id], Active = true }));

        Assert.That(setStatus.Success, Is.True, setStatus.Message);
        Assert.That(fromSource, Is.Not.Null);
        Assert.That(sent, Is.Not.Null);
        Assert.That(JsonSerializer.Serialize(fromSource), Is.EqualTo(sent));
    }

    private async Task<TaskWizardCreateModel> ModelAsync(int propertyId, string name, int? form = null)
    {
        var danish = await MicrotingDbContext!.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id).SingleAsync();
        return new TaskWizardCreateModel
        {
            PropertyId = propertyId, FolderId = FolderOf(propertyId), EformId = form ?? await CreateFormAsync("Skema", "Note"),
            Translates = [new CommonTranslationsModel { LanguageId = danish, Name = name, Description = "Se skemaet" }],
            StartDate = new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), RepeatType = RepeatType.Week, RepeatEvery = 1,
            Status = TaskWizardStatuses.Active, Sites = [SiteId], ComplianceEnabled = true
        };
    }

    private async Task<List<int>> AreaRulePlanningIdsAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AreaRulePlannings.Select(x => x.Id).ToListAsync();
    }

    private sealed class SwitchableCore(TaskWizardCoreCreatorTests test) : IEFormCoreService
    {
        public async Task<eFormCore.Core> GetCore() =>
            test._coreFails ? throw new InvalidOperationException("The SDK is down.") : await test.SdkAsync();

        public void LogEvent(string appendText) { }
        public void LogException(string appendText) { }
    }
}
