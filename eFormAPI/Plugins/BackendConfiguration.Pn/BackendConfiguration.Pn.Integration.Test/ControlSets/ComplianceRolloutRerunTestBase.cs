#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.Json;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceRollouts;
using BackendConfiguration.Pn.Infrastructure.Models.TaskWizard;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The tenant of the re-run fixtures (p3s4): <see cref="ComplianceRolloutTestBase"/> plus a wizard create that can
/// throw, a calendar writer that can throw, and helpers that change a template, a link or a task the way an
/// administrator or a crash would.
/// </summary>
public abstract class ComplianceRolloutRerunTestBase : ComplianceRolloutTestBase
{
    protected const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The text of the exception the wizard throws while <see cref="WizardThrows"/> is true.</summary>
    protected const string SecretExceptionText = "Duplicate entry 'secret-sql-detail' for key 'PRIMARY'";

    /// <summary>While true, the wizard's create throws <see cref="SecretExceptionText"/>.</summary>
    protected bool WizardThrows;

    /// <summary>While true, the calendar writer throws after the wizard made the task.</summary>
    protected bool WriterThrows;

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<ITaskWizardCoreCreator>(sp => new ThrowingWizard(this,
            (BackendConfigurationTaskWizardService)sp.GetRequiredService<IBackendConfigurationTaskWizardService>()));
        services.AddTransient<ControlTaskWriter>(sp => new SwitchableWriter(this,
            sp.GetRequiredService<BackendConfigurationPnDbContext>(), sp.GetRequiredService<ItemsPlanningPnDbContext>(),
            sp.GetRequiredService<IBackendConfigurationCalendarService>(), sp.GetRequiredService<IUserService>()));
    }

    [SetUp]
    public void NothingThrows()
    {
        WizardThrows = false;
        WriterThrows = false;
    }

    /// <summary>A property with the tenant's worker in a group of its own; returns the property and the group.</summary>
    protected async Task<(int Property, int Group)> PropertyWithGroupAsync(string name)
    {
        var property = await SeedPropertyAsync(name);
        var group = await SeedWorkerTagAsync($"Hold {name}", property, SiteId);
        return (property, group);
    }

    protected Task<int> WeeklyTemplateAsync(string name) =>
        TemplateAsync(name, new SeedField("Aflæst", FieldFrequencyUnit.Week, 1));

    /// <summary>A rollout of a set with the templates on the property, run once; all New.</summary>
    protected async Task<int> RolledOutAsync(int property, int group, params (int TemplateId, ControlAppliesTo AppliesTo)[] templates)
    {
        var rolloutId = await CreateRolloutAsync(
            NewRollout(await SetWithAsync($"Sæt {Guid.NewGuid():N}", templates), group, property));
        var result = await RunAgainAsync(rolloutId, property);
        Assert.That(result.Failed, Is.Zero, string.Join("; ", result.Messages));
        return rolloutId;
    }

    /// <summary>A new run of the rollout on one property.</summary>
    protected async Task<ControlPropertyRunResultModel> RunAgainAsync(int rolloutId, int property)
    {
        var run = await StartRunAsync(rolloutId);
        var result = await RunPropertyAsync(rolloutId, run.RunId, property);
        Assert.That(result.Model, Is.Not.Null, result.Message);
        return result.Model;
    }

    protected async Task<ControlTaskLink> LinkOfAsync(int property, int templateId, int locationKey = 0)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == property && x.ControlTemplateId == templateId && x.LocationKey == locationKey)
            .OrderByDescending(x => x.Generation).FirstAsync();
    }

    protected async Task SetStateAsync(int linkId, ControlState state)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlTaskLinks.Where(x => x.Id == linkId).ExecuteUpdateAsync(s => s.SetProperty(x => x.State, state));
    }

    /// <summary>Changes a template's Danish name and fields through part 2's publish path.</summary>
    protected async Task EditTemplateAsync(int templateId, string? danishName = null,
        FieldFrequencyUnit? unit = null, int? every = null)
    {
        var model = (await TemplatesAsync(x => x.GetAsync(templateId))).Model;
        if (danishName != null)
        {
            model.Texts.Single(x => x.LanguageId == DanishLanguageId).Name = danishName;
        }

        if (unit != null)
        {
            foreach (var field in model.Fields)
            {
                field.FrequencyUnit = unit;
                field.FrequencyEvery = every;
            }
        }

        var saved = await RequestAsync((ComplianceTemplateService x) => x.SaveFormAsync(templateId, model,
            CancellationToken.None));
        Assert.That(saved.Success, Is.True, saved.Message);
    }

    /// <summary>The task's Danish name, as the task list shows it.</summary>
    protected async Task<string> TaskNameAsync(int areaRulePlanningId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AreaRuleTranslations
            .Where(x => x.LanguageId == DanishLanguageId && x.WorkflowState != Removed
                        && x.AreaRule.AreaRulesPlannings.Any(p => p.Id == areaRulePlanningId))
            .Select(x => x.Name).SingleAsync();
    }

    protected async Task<AreaRulePlanning> TaskAsync(int areaRulePlanningId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AreaRulePlannings.AsNoTracking().Include(x => x.AreaRule)
            .SingleAsync(x => x.Id == areaRulePlanningId);
    }

    protected async Task<List<int>> WorkerTagsOfAsync(int areaRulePlanningId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AreaRulePlanningWorkerTags
            .Where(x => x.AreaRulePlanningId == areaRulePlanningId && x.WorkflowState != Removed)
            .Select(x => x.TagId).ToListAsync();
    }

    protected async Task<int> RunCountAsync(int rolloutId, Func<ControlRolloutRun, int> count)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var run = await db.ControlRolloutRuns.AsNoTracking().Where(x => x.ControlRolloutId == rolloutId)
            .OrderByDescending(x => x.RunNumber).FirstAsync();
        return count(run);
    }

    protected static JsonElement PendingOf(ControlTaskLink link)
    {
        Assert.That(link.PendingChange, Is.Not.Null, "a pending change");
        return JsonDocument.Parse(link.PendingChange!).RootElement;
    }

    private sealed class ThrowingWizard(ComplianceRolloutRerunTestBase test, ITaskWizardCoreCreator inner)
        : ITaskWizardCoreCreator
    {
        public Task<(OperationResult Result, int AreaRulePlanningId)> CreateTaskCoreAsync(
            TaskWizardCreateModel createModel)
        {
            if (test.WizardThrows)
            {
                throw new InvalidOperationException(SecretExceptionText);
            }

            return test.WizardFails
                ? Task.FromResult((new OperationResult(false, "Opgaven kunne ikke oprettes"), 0))
                : inner.CreateTaskCoreAsync(createModel);
        }
    }

    private sealed class SwitchableWriter(ComplianceRolloutRerunTestBase test, BackendConfigurationPnDbContext db,
        ItemsPlanningPnDbContext itemsPlanning, IBackendConfigurationCalendarService calendar, IUserService user)
        : ControlTaskWriter(db, itemsPlanning, calendar, user)
    {
        internal override Task WriteAsync(int areaRulePlanningId, DateTime startDate, int repeatType,
            double startHour, double duration, int workerTagId, CancellationToken ct) =>
            test.WriterThrows
                ? throw new InvalidOperationException(SecretExceptionText)
                : base.WriteAsync(areaRulePlanningId, startDate, repeatType, startHour, duration, workerTagId, ct);
    }
}
