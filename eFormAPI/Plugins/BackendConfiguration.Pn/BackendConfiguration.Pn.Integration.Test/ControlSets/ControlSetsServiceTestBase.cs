#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// The tenant of the control set and draft fixtures: <see cref="ControlSetsTestBase"/> with the compliance module
/// switched on, part 2's template service (real form writer; a fake translator answering "[target] source") and the
/// set and draft services as the plugin registers them. Every test starts with no set, rollout, link or draft.
/// </summary>
public abstract class ControlSetsServiceTestBase : ControlSetsTestBase
{
    protected int DanishLanguageId;

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<IComplianceFormWriter, ComplianceFormWriter>();
        services.AddTransient<ITemplateTranslationFiller>(_ => new TemplateTranslationFiller(
            (text, target) => Task.FromResult(new OperationDataResult<string>(true, "", $"[{target}] {text}")),
            NullLogger<TemplateTranslationFiller>.Instance));
        services.AddTransient<ComplianceTemplateService>();
        services.AddTransient<IComplianceTemplateService>(sp => sp.GetRequiredService<ComplianceTemplateService>());
        services.AddTransient<IComplianceControlSetService, ComplianceControlSetService>();
        services.AddTransient<IComplianceTemplateDraftService, ComplianceTemplateDraftService>();
    }

    [SetUp]
    public async Task CompliancePartThreeTenant()
    {
        await SwitchOnAsync();
        DanishLanguageId = await MicrotingDbContext!.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id)
            .SingleAsync();
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlTaskLinks.ExecuteDeleteAsync();
        await db.ControlRolloutRuns.ExecuteDeleteAsync();
        await db.ControlRolloutProperties.ExecuteDeleteAsync();
        await db.ControlRolloutTemplates.ExecuteDeleteAsync();
        await db.ControlRollouts.ExecuteDeleteAsync();
        await db.ControlSetTemplates.ExecuteDeleteAsync();
        await db.ControlSets.ExecuteDeleteAsync();
        await db.ControlTemplateDrafts.ExecuteDeleteAsync();
    }

    protected Task<T> SetsAsync<T>(Func<IComplianceControlSetService, Task<T>> call) => RequestAsync(call);

    protected Task<T> TemplatesAsync<T>(Func<IComplianceTemplateService, Task<T>> call) => RequestAsync(call);

    protected Task<T> DraftsAsync<T>(Func<IComplianceTemplateDraftService, Task<T>> call) => RequestAsync(call);

    protected static Task<int> StatusOfAsync(Func<Task> call) => ComplianceTemplateTestKit.StatusOfAsync(call);

    /// <summary>One field of a seeded template: a number field with its "Vis feltet" (null unit = "Altid").</summary>
    protected sealed record SeedField(string Label, FieldFrequencyUnit? Unit = null, int? Every = null);

    protected ComplianceFieldModel NewField(SeedField field) => new()
    {
        FieldType = FieldTypes.Number,
        Texts = [new ComplianceFieldTextModel { LanguageId = DanishLanguageId, Label = field.Label }],
        FrequencyUnit = field.Unit,
        FrequencyEvery = field.Every
    };

    /// <summary>A tenant template ("Planlagt kontrol") with the fields, saved through part 2's service.</summary>
    protected async Task<int> TemplateAsync(string name, params SeedField[] fields)
    {
        var created = await TemplatesAsync(x => x.CreateAsync(new ComplianceTemplateCreateModel
        {
            Name = name, Type = ControlTemplateType.ScheduledControl
        }));
        Assert.That(created.Success, Is.True, created.Message);
        if (fields.Length > 0)
        {
            var model = (await TemplatesAsync(x => x.GetAsync(created.Model))).Model;
            model.Fields = fields.Select(NewField).ToList();
            var saved = await TemplatesAsync(x => x.UpdateAsync(model.Id, model));
            Assert.That(saved.Success, Is.True, saved.Message);
        }

        return created.Model;
    }

    protected async Task<int> NewSetAsync(string name, string? description = null)
    {
        var created = await SetsAsync(x => x.CreateAsync(
            new Infrastructure.Models.ComplianceControlSets.ControlSetCreateModel { Name = name, Description = description }));
        Assert.That(created.Success, Is.True, created.Message);
        return created.Model;
    }

    protected async Task LockSetAsync(int setId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlSets.Where(x => x.Id == setId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsLocked, true));
    }

    /// <summary>A rollout of the set, as part 3's rollout step will write one.</summary>
    protected async Task<int> RolloutAsync(int setId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var rollout = new ControlRollout
        {
            ControlSetId = setId, Name = "Udrulning", DefaultStartDate = DateTime.UtcNow.Date, DefaultWorkerTagId = 1,
            StartHour = 9, Duration = 1
        };
        await rollout.Create(db);
        return rollout.Id;
    }

    protected async Task RunAsync(int rolloutId, DateTime startedAt, int runNumber = 1)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await new ControlRolloutRun { ControlRolloutId = rolloutId, RunNumber = runNumber, StartedAt = startedAt }
            .Create(db);
    }

    /// <summary>A control of the template on <see cref="FieldFrequencyTestBase.PropertyId"/> in the given state.</summary>
    protected async Task<ControlTaskLink> LinkAsync(int templateId, ControlState state, int generation = 1)
    {
        var setId = await NewSetAsync($"Sæt til link {Guid.NewGuid():N}");
        var rolloutId = await RolloutAsync(setId);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var link = new ControlTaskLink
        {
            ControlRolloutId = rolloutId, PropertyId = PropertyId, ControlTemplateId = templateId, LocationKey = 0,
            Part = ControlTaskPart.Main, Generation = generation, State = state, WrittenName = "Kontrol",
            ClosedAt = state == ControlState.Closed ? DateTime.UtcNow : null
        };
        await link.Create(db);
        return link;
    }
}
