#nullable enable
// The usage check reads the control and shared-area tables on NewTableGuard's list, so these tests live in part 3's
// namespace, which the guard exempts. The endpoints are behind ComplianceModuleFilter: a tenant without the module
// never reaches them.
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceProperties;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using BackendConfiguration.Pn.Integration.Test.ComplianceProperties;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.ComplianceProperties;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;

/// <summary>
/// EM-2 against the real databases: "Slet ejendom" is refused, by the usage list and by the server, while anything
/// uses the property (EJD-delete A), and soft-deletes a free one; an empty Navn makes the address the name
/// (EJD-name C). Fictional data only; every street is unique per test.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class CompliancePropertyDeleteTests : CompliancePropertiesTestBase
{
    private CompliancePropertyDeleteService Deletes()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        var old = new BackendConfigurationPropertiesService(LederTestData.CoreHelper(Core),
            ServiceCaller(ActorId, isAdmin: true), BackendConfigurationPnDbContext!, localization,
            ItemsPlanningPnDbContext!, Substitute.For<IPluginDbOptions<BackendConfigurationBaseSettings>>(),
            TestContextLogger<BackendConfigurationPropertiesService>.Instance, Substitute.For<ITailBiteSetupService>());
        return new CompliancePropertyDeleteService(BackendConfigurationPnDbContext!, old);
    }

    private async Task<int> CreateAsync() => (await Sut().CreateAsync(Model())).Model!.Id;

    [Test]
    public async Task Delete_OfAFreeProperty_SoftDeletesIt_AndTheOverviewNoLongerListsIt()
    {
        var id = await CreateAsync();

        // The seed has "00. Logbøger", so the create gave the property its Logbøger area: the exemption is exercised.
        Assert.That(await BackendConfigurationPnDbContext!.AreaProperties.CountAsync(x =>
            x.PropertyId == id && x.WorkflowState != Removed), Is.EqualTo(1));
        var usage = await Deletes().UsageAsync(id);
        var result = await Deletes().DeleteAsync(id);

        Assert.That(usage.Model!.Items, Is.Empty, "a new property is used by nothing, not by its own Logbøger area");
        Assert.That(result.Success, Is.True, result.Message);
        Assert.That((await StoredAsync(id)).WorkflowState, Is.EqualTo(Removed));
        Assert.That((await Sut().IndexAsync(new PropertyOverviewRequest())).Model!.Items.Select(x => x.Id),
            Does.Not.Contain(id));
        Assert.That(await RefusalAsync(() => Deletes().DeleteAsync(id)), Is.EqualTo(CompliancePropertyErrors.NotFound));
    }

    [TestCase(PropertyUsageKeys.Workers)]
    [TestCase(PropertyUsageKeys.Controls)]
    [TestCase(PropertyUsageKeys.Rollouts)]
    [TestCase(PropertyUsageKeys.Areas)]
    [TestCase(PropertyUsageKeys.AdhocTasks)]
    [TestCase(PropertyUsageKeys.Tasks)]
    [TestCase(PropertyUsageKeys.Files)]
    [TestCase(PropertyUsageKeys.TailBite)]
    public async Task Delete_WhileTheProperty_IsUsed_IsRefused_AndTheUsageNamesWhy(string key)
    {
        var id = await CreateAsync();
        await UseAsync(id, key);

        var usage = await Deletes().UsageAsync(id);

        Assert.That(usage.Model!.Items.Select(x => (x.Key, x.Count)), Is.EqualTo(new[] { (key, 1) }));
        Assert.That(await RefusalAsync(() => Deletes().DeleteAsync(id)), Is.EqualTo(CompliancePropertyErrors.InUse));
        Assert.That((await StoredAsync(id)).WorkflowState, Is.Not.EqualTo(Removed));
    }

    [Test]
    public async Task Delete_IsNotBlockedByRowsThatNoLongerUseTheProperty()
    {
        var id = await CreateAsync();
        var db = BackendConfigurationPnDbContext!;
        var worker = new PropertyWorker
        {
            PropertyId = id, WorkerId = 1, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        };
        await worker.Create(db);
        await worker.Delete(db);
        await new PropertyLocation
        {
            PropertyId = id, Kind = PropertyLocationKind.Stable, Name = $"Lukket {Guid.NewGuid():N}",
            ClosedAt = DateTime.UtcNow, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(db);
        await new PropertyLocation
        {
            PropertyId = id, Kind = PropertyLocationKind.PropertyRoot, Name = "Rod", CreatedByUserId = ActorId,
            UpdatedByUserId = ActorId
        }.Create(db);
        await new TailBiteProperty
        {
            PropertyId = id, Enabled = false, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(db);
        Assert.That((await Deletes().UsageAsync(id)).Model!.Items, Is.Empty);
        Assert.That((await Deletes().DeleteAsync(id)).Success, Is.True);
    }

    [Test]
    public async Task EmptyName_SavesTheAddressAsTheName_AndTheOverviewShowsIt_AndItFollowsAnAddressChange()
    {
        var model = Model(name: " ");

        var id = (await Sut().CreateAsync(model)).Model!.Id;

        var line = CompliancePropertiesService.AddressLine(model.Street!, "6600", "Vejen");
        var row = (await Sut().IndexAsync(new PropertyOverviewRequest())).Model!.Items.Single(x => x.Id == id);
        Assert.That(row.Name, Is.EqualTo(line));
        Assert.That(await TagNameAsync(await StoredAsync(id)), Is.EqualTo($"0. {line}"));

        var moved = Model(name: "", street: $"Nyvej {Guid.NewGuid():N}");
        Assert.That((await Sut().UpdateAsync(id, moved)).Success, Is.True);
        Assert.That((await StoredAsync(id)).Name,
            Is.EqualTo(CompliancePropertiesService.AddressLine(moved.Street!, "6600", "Vejen")));
    }

    [Test]
    public async Task AGivenName_IsKept_WhenTheAddressChanges()
    {
        var name = $"Hedegård {Guid.NewGuid():N}";
        var id = (await Sut().CreateAsync(Model(name: name))).Model!.Id;

        await Sut().UpdateAsync(id, Model(name: name, street: $"Nyvej {Guid.NewGuid():N}"));

        Assert.That((await StoredAsync(id)).Name, Is.EqualTo(name));
    }

    /// <summary>One live row of the kind <paramref name="key"/> names.</summary>
    private async Task UseAsync(int propertyId, string key)
    {
        var db = BackendConfigurationPnDbContext!;
        switch (key)
        {
            case PropertyUsageKeys.Workers:
                await new PropertyWorker
                {
                    PropertyId = propertyId, WorkerId = 1, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
                }.Create(db);
                break;
            case PropertyUsageKeys.Controls:
                await new ControlTaskLink
                {
                    ControlRolloutId = await RolloutAsync(), PropertyId = propertyId, ControlTemplateId = 1,
                    LocationKey = 0, Part = ControlTaskPart.Main, Generation = 1, State = ControlState.Running,
                    WrittenName = "Kontrol", LastChange = ControlChange.New, CreatedByUserId = ActorId,
                    UpdatedByUserId = ActorId
                }.Create(db);
                break;
            case PropertyUsageKeys.Rollouts:
                await new ControlRolloutProperty
                {
                    ControlRolloutId = await RolloutAsync(), PropertyId = propertyId, CreatedByUserId = ActorId,
                    UpdatedByUserId = ActorId
                }.Create(db);
                break;
            case PropertyUsageKeys.Areas:
                await new PropertyLocation
                {
                    PropertyId = propertyId, Kind = PropertyLocationKind.Stable, Name = $"Stald {Guid.NewGuid():N}",
                    CreatedByUserId = ActorId, UpdatedByUserId = ActorId
                }.Create(db);
                break;
            case PropertyUsageKeys.AdhocTasks:
                await new AdhocTaskEntity
                {
                    Title = "Opgave", Description = "", PropertyId = propertyId, CreatedByUserId = ActorId,
                    UpdatedByUserId = ActorId
                }.Create(db);
                break;
            case PropertyUsageKeys.Tasks:
                var area = new Area { CreatedByUserId = ActorId, UpdatedByUserId = ActorId };
                await area.Create(db);
                await new AreaRule
                {
                    AreaId = area.Id, PropertyId = propertyId, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
                }.Create(db);
                break;
            case PropertyUsageKeys.Files:
                await ArchiveTestData.FileAsync(db, null, propertyIds: [propertyId]);
                break;
            case PropertyUsageKeys.TailBite:
                await new TailBiteProperty
                {
                    PropertyId = propertyId, Enabled = true, EnabledAt = DateTime.UtcNow, CreatedByUserId = ActorId,
                    UpdatedByUserId = ActorId
                }.Create(db);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(key), key, null);
        }
    }

    private async Task<int> RolloutAsync()
    {
        var set = new ControlSet { Name = "Sæt", CreatedByUserId = ActorId, UpdatedByUserId = ActorId };
        await set.Create(BackendConfigurationPnDbContext!);
        var rollout = new ControlRollout
        {
            ControlSetId = set.Id, Name = "Udrulning", DefaultStartDate = DateTime.UtcNow.Date, DefaultWorkerTagId = 0,
            StartHour = 9, Duration = 1, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        };
        await rollout.Create(BackendConfigurationPnDbContext!);
        return rollout.Id;
    }
}
