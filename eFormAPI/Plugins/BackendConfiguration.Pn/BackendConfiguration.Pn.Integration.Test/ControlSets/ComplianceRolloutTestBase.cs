#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceControlSets;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceRollouts;
using BackendConfiguration.Pn.Infrastructure.Models.TaskWizard;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.TaskTranslation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eFormApi.BasePn.Abstractions.Translation;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The tenant of the rollout fixtures (p3s3): <see cref="ControlSetsServiceTestBase"/> (switch on) plus the rollout
/// services as the plugin registers them, the task wizard's translation filler with a substitute translator that a
/// test can inspect, and a wizard create that a test can make fail.
/// </summary>
public abstract class ComplianceRolloutTestBase : ControlSetsServiceTestBase
{
    protected ITranslationService Translator = null!;

    /// <summary>While true, the wizard's create answers a failure without writing anything.</summary>
    protected bool WizardFails;

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        Translator = Substitute.For<ITranslationService>();
        Translator.IsConfigured.Returns(true);
        services.AddSingleton(Translator);
        services.AddTransient<ITaskTranslationFiller, TaskTranslationFiller>();
        services.AddTransient<ITaskWizardCoreCreator>(sp => new SwitchableWizard(this,
            (BackendConfigurationTaskWizardService)sp.GetRequiredService<IBackendConfigurationTaskWizardService>()));
        ComplianceRolloutRegistrations.Add(services);
    }

    [SetUp]
    public void WizardWorks() => WizardFails = false;

    protected Task<T> RolloutsAsync<T>(Func<IComplianceRolloutService, Task<T>> call) => RequestAsync(call);

    /// <summary>The next day on or after today (UTC) that is <paramref name="day"/>, at midnight.</summary>
    protected static DateTime NextOnOrAfterToday(DayOfWeek day)
    {
        var today = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);
        return today.AddDays(((int)day - (int)today.DayOfWeek + 7) % 7);
    }

    /// <summary>A live Compliance place on the property.</summary>
    protected async Task<int> PlaceAsync(int propertyId, PropertyLocationKind kind, string name)
    {
        var made = await RequestAsync((IComplianceLocationService x) => x.CreateAsync(propertyId,
            new PropertyLocationCreateModel { Kind = kind, Name = name }));
        Assert.That(made.Success, Is.True, made.Message);
        return made.Model;
    }

    /// <summary>A set with the templates in order.</summary>
    protected async Task<int> SetWithAsync(string name, params (int TemplateId, ControlAppliesTo AppliesTo)[] templates)
    {
        var setId = await NewSetAsync(name);
        var saved = await SetsAsync(x => x.ReplaceTemplatesAsync(setId, templates
            .Select(t => new ControlSetTemplateModel { ControlTemplateId = t.TemplateId, AppliesTo = t.AppliesTo })
            .ToList()));
        Assert.That(saved.Success, Is.True, saved.Message);
        return setId;
    }

    protected static ControlRolloutModel NewRollout(int setId, int workerTagId, params int[] propertyIds) => new()
    {
        ControlSetId = setId, Name = "Udrulning", DefaultStartDate = NextOnOrAfterToday(DayOfWeek.Wednesday),
        DefaultWorkerTagId = workerTagId, StartHour = 7.5, Duration = 2,
        Properties = propertyIds.Select(p => new ControlRolloutPropertyModel { PropertyId = p }).ToList()
    };

    protected async Task<int> CreateRolloutAsync(ControlRolloutModel model)
    {
        var created = await RolloutsAsync(x => x.CreateAsync(model));
        Assert.That(created.Success, Is.True, created.Message);
        return created.Model;
    }

    protected async Task<ControlRolloutRunModel> StartRunAsync(int rolloutId)
    {
        var run = await RolloutsAsync(x => x.StartRunAsync(rolloutId));
        Assert.That(run.Success, Is.True, run.Message);
        return run.Model;
    }

    protected Task<OperationDataResult<ControlPropertyRunResultModel>> RunPropertyAsync(int rolloutId, int runId,
        int propertyId) => RolloutsAsync(x => x.RunPropertyAsync(rolloutId, runId, propertyId));

    /// <summary>The live task ids (AreaRulePlannings) of a property made from a form.</summary>
    protected async Task<List<int>> TasksOfFormAsync(int propertyId, int checkListId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AreaRulePlannings
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Constants.WorkflowStates.Removed
                        && x.AreaRule.EformId == checkListId)
            .Select(x => x.Id).ToListAsync();
    }

    protected async Task<int> CheckListOfAsync(int templateId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTemplates.Where(x => x.Id == templateId).Select(x => x.CheckListId).SingleAsync();
    }

    private sealed class SwitchableWizard(ComplianceRolloutTestBase test, ITaskWizardCoreCreator inner)
        : ITaskWizardCoreCreator
    {
        public Task<(OperationResult Result, int AreaRulePlanningId)> CreateTaskCoreAsync(
            TaskWizardCreateModel createModel) =>
            test.WizardFails
                ? Task.FromResult((new OperationResult(false, "Opgaven kunne ikke oprettes"), 0))
                : inner.CreateTaskCoreAsync(createModel);
    }
}
