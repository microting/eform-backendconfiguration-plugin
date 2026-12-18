#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.ComplianceCleanup;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using NSubstitute;

/// <summary>
/// What deleting a property does to its controls (p3s7, section 9 of the design): the tasks the controls made, the
/// links, the rollout rows, the own points and the places all go, with the switch on or off, and a failure never undoes
/// the property delete. The properties service is built as the plugin registers it, with the cleanup as its optional
/// last parameter; the cleanup's task deletes go through the real task wizard, except that one test makes it throw.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlCleanupTests : ControlSetsServiceTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private bool _failTaskDeletes;
    private readonly List<(LogLevel Level, string Message, Exception? Error)> _logged = [];

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<IControlCleanupService>(sp =>
        {
            var real = sp.GetRequiredService<IBackendConfigurationTaskWizardService>();
            var wizard = Substitute.For<IBackendConfigurationTaskWizardService>();
            wizard.DeleteTaskDeferredRetraction(Arg.Any<int>(), Arg.Any<bool>()).Returns(call =>
                _failTaskDeletes
                    ? throw new InvalidOperationException("the task delete failed")
                    : real.DeleteTaskDeferredRetraction(call.ArgAt<int>(0), call.ArgAt<bool>(1)));
            var user = Substitute.For<IUserService>();
            user.UserId.Returns(1);
            return new ControlCleanupService(sp.GetRequiredService<BackendConfigurationPnDbContext>(), wizard,
                sp.GetRequiredService<IComplianceTemplateService>(), user, new ListLogger(_logged));
        });
        services.AddTransient(sp =>
        {
            var core = sp.GetRequiredService<IEFormCoreService>();
            var user = Substitute.For<IUserService>();
            user.UserId.Returns(1);
            return new BackendConfigurationPropertiesService(core, user,
                sp.GetRequiredService<BackendConfigurationPnDbContext>(), sp.GetRequiredService<IBackendConfigurationLocalizationService>(),
                sp.GetRequiredService<ItemsPlanningPnDbContext>(),
                Substitute.For<IPluginDbOptions<BackendConfigurationBaseSettings>>(),
                TestContextLogger<BackendConfigurationPropertiesService>.Instance, Substitute.For<ITailBiteSetupService>(),
                sp.GetRequiredService<IControlCleanupService>());
        });
    }

    [SetUp]
    public async Task OneTaskAndNoFailure()
    {
        _failTaskDeletes = false;
        _logged.Clear();
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
    }

    private sealed class ListLogger(List<(LogLevel, string, Exception?)> into) : ILogger<ControlCleanupService>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => into.Add((logLevel, formatter(state, exception), exception));
    }

    /// <summary>Everything part 3 keeps on <see cref="FieldFrequencyTestBase.PropertyId"/>, and the ids of what it names.</summary>
    private sealed record Controls(int LinkId, int OwnLinkId, int RolloutPropertyId, int PlaceId, int PlaceModuleId,
        int MainTemplateId, int OwnTemplateId, int OwnFormId);

    private async Task<Controls> SeedControlsAsync()
    {
        var main = await TemplateAsync("Kontrol", new SeedField("Tæller"));
        var own = await TemplateAsync("Kontrol - egne punkter", new SeedField("Egen"));
        var link = await LinkAsync(main, ControlState.Running);
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlTaskLinks.Where(x => x.Id == link.Id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.AreaRulePlanningId, TaskId).SetProperty(x => x.ItemPlanningId, PlanningId)
            .SetProperty(x => x.WrittenCheckListId, FormId));
        var ownLink = new ControlTaskLink
        {
            ControlRolloutId = link.ControlRolloutId, PropertyId = PropertyId, ControlTemplateId = own, LocationKey = 0,
            Part = ControlTaskPart.OwnPoints, Generation = 1, State = ControlState.Running, WrittenName = "Egne punkter"
        };
        await ownLink.Create(db);
        var rolloutProperty = new ControlRolloutProperty { ControlRolloutId = link.ControlRolloutId, PropertyId = PropertyId };
        await rolloutProperty.Create(db);
        var place = new PropertyLocation { PropertyId = PropertyId, Kind = PropertyLocationKind.Stable, Name = "Stald 1" };
        await place.Create(db);
        var module = new PropertyLocationModule { PropertyLocationId = place.Id, Module = LocationModule.Compliance };
        await module.Create(db);
        var form = new ControlOwnPointForm
        {
            ControlTemplateId = own, ForControlTemplateId = main, PropertyId = PropertyId, LocationKey = place.Id
        };
        await form.Create(db);
        return new Controls(link.Id, ownLink.Id, rolloutProperty.Id, place.Id, module.Id, main, own, form.Id);
    }

    /// <summary>The task is in an area the property does not link, so the property delete's own loop never reaches it.</summary>
    private async Task UnlinkTheLogbookAreaAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var areaProperties = db.AreaProperties.Where(x => x.PropertyId == PropertyId);
        await db.ProperyAreaFolders.Where(x => areaProperties.Any(a => a.Id == x.ProperyAreaAsignmentId)).ExecuteDeleteAsync();
        await areaProperties.ExecuteDeleteAsync();
    }

    private Task<bool> CleanUpAsync() => RequestAsync(async (IControlCleanupService x) =>
    {
        await x.PropertyDeletedAsync(PropertyId);
        return true;
    });

    private Task<OperationResult> DeletePropertyAsync() =>
        RequestAsync((BackendConfigurationPropertiesService x) => x.Delete(PropertyId));

    private async Task AssertEverythingGoneAsync(Controls c)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.Multiple(() =>
        {
            Assert.That(db.AreaRulePlannings.Single(x => x.Id == TaskId).WorkflowState, Is.EqualTo(Removed), "task");
            Assert.That(db.ControlTaskLinks.Where(x => x.PropertyId == PropertyId).Select(x => x.WorkflowState),
                Is.All.EqualTo(Removed), "links");
            Assert.That(db.ControlRolloutProperties.Where(x => x.PropertyId == PropertyId).Select(x => x.WorkflowState),
                Is.All.EqualTo(Removed), "rollout properties");
            Assert.That(db.ControlOwnPointForms.Where(x => x.PropertyId == PropertyId).Select(x => x.WorkflowState),
                Is.All.EqualTo(Removed), "own point forms");
            Assert.That(db.ControlTemplates.Single(x => x.Id == c.OwnTemplateId).WorkflowState, Is.EqualTo(Removed),
                "own point template");
            Assert.That(db.ControlTemplates.Single(x => x.Id == c.MainTemplateId).WorkflowState, Is.Not.EqualTo(Removed),
                "the main template is not the property's");
            Assert.That(db.PropertyLocations.Where(x => x.PropertyId == PropertyId).Select(x => x.WorkflowState),
                Is.All.EqualTo(Removed), "places");
            Assert.That(db.PropertyLocationModules.Where(x => x.PropertyLocationId == c.PlaceId).Select(x => x.WorkflowState),
                Is.All.EqualTo(Removed), "place modules");
        });
    }

    [Test]
    public async Task Delete_PropertyWithControls_DeletesLiveTasks_Links_RolloutRows_OwnPoints_Places()
    {
        var controls = await SeedControlsAsync();

        var result = await DeletePropertyAsync();

        Assert.That(result.Success, Is.True, result.Message);
        await AssertEverythingGoneAsync(controls);
    }

    [Test]
    public async Task Delete_PropertyWithControlInUnlinkedLogbookArea_DeletesThatTaskToo()
    {
        var controls = await SeedControlsAsync();
        await UnlinkTheLogbookAreaAsync();

        var result = await DeletePropertyAsync();

        Assert.That(result.Success, Is.True, result.Message);
        await AssertEverythingGoneAsync(controls);
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.AreaRulePlannings.Where(x => x.Id == TaskId).Select(x => x.WorkflowState).SingleAsync(),
            Is.EqualTo(Removed));
    }

    [Test]
    public async Task Cleanup_Throws_LoggedToSentry_PropertyStillDeleted_SecondCallFinishes()
    {
        var controls = await SeedControlsAsync();
        await UnlinkTheLogbookAreaAsync();
        _failTaskDeletes = true;

        var result = await DeletePropertyAsync();

        Assert.That(result.Success, Is.True, "the property delete is not undone: " + result.Message);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.Properties.Where(x => x.Id == PropertyId).Select(x => x.WorkflowState).SingleAsync(),
                Is.EqualTo(Removed), "property");
            Assert.That(await db.ControlTaskLinks.Where(x => x.Id == controls.LinkId).Select(x => x.WorkflowState)
                .SingleAsync(), Is.Not.EqualTo(Removed), "the link stays, so a later call finds the work");
            Assert.That(await db.AreaRulePlannings.Where(x => x.Id == TaskId).Select(x => x.WorkflowState).SingleAsync(),
                Is.Not.EqualTo(Removed), "the task was not deleted");
        }

        Assert.That(_logged.Where(x => x.Level == LogLevel.Error && x.Error is InvalidOperationException).ToList(), Has.Count.EqualTo(1),
            "logged once, with the exception");

        _failTaskDeletes = false;
        await CleanUpAsync();

        await AssertEverythingGoneAsync(controls);
    }

    [Test]
    public async Task Cleanup_RunsWithSwitchOff_WhenRowsExist()
    {
        var controls = await SeedControlsAsync();
        await UnlinkTheLogbookAreaAsync();
        await SwitchOffAsync();

        var result = await DeletePropertyAsync();

        Assert.That(result.Success, Is.True, result.Message);
        await AssertEverythingGoneAsync(controls);
    }

    [Test]
    public async Task Cleanup_SecondCallWhenNothingIsLeft_ChangesNothing()
    {
        var controls = await SeedControlsAsync();
        await DeletePropertyAsync();
        var versions = await CountRowsAsync("ControlTaskLinkVersions");

        await CleanUpAsync();

        Assert.That(await CountRowsAsync("ControlTaskLinkVersions"), Is.EqualTo(versions));
        await AssertEverythingGoneAsync(controls);
    }
}
