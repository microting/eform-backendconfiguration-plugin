#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.AssignmentWorker;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ChemicalInventoryService;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using Microsoft.EntityFrameworkCore;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using NSubstitute;
using WorkerRole = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.WorkerRole;

/// <summary>
/// MED-delete B (René, 29 Dec 2026; it applies to existing customers too): a worker resigned more than five years ago
/// is no longer listed: not in the old property-workers page's resigned list, not in Compliance (ny)'s Ophørte tab or
/// its count, not in the properties assignment lists, not in Kemi's worker permissions. One resigned five years minus
/// a day ago is still listed, and so is one resigned exactly five years ago today (the mark is reached, not passed).
/// The rule is the same with the Compliance module switch off and on. Names still resolve by id.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ResignedWorkerRetentionTests : LederWorkerTestBase
{
    private sealed record Three(string LastName, int Hidden, int Recent, int Boundary);

    [SetUp]
    public async Task SeedRolesAndSwitchOff()
    {
        var db = BackendConfigurationPnDbContext!;
        await db.PluginConfigurationValues.Where(x => x.Name == ComplianceModuleSwitch.SettingName)
            .ExecuteDeleteAsync();
        if (await db.WorkerRoles.AnyAsync())
        {
            return;
        }

        // The base migration seeds the roles; EnsureCreated does not run it.
        await new WorkerRole
        {
            Key = "employee", Name = "employee", SortOrder = 1, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(db);
    }

    private async Task SwitchOnAsync()
    {
        BackendConfigurationPnDbContext!.PluginConfigurationValues.Add(new PluginConfigurationValue
            { Name = ComplianceModuleSwitch.SettingName, Value = "true" });
        await BackendConfigurationPnDbContext.SaveChangesAsync();
    }

    private ComplianceWorkersService Sut()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        return new ComplianceWorkersService(AdminService(), BackendConfigurationPnDbContext!,
            LederTestData.CoreHelper(Core), ServiceCaller(ActorId, isAdmin: true), localization);
    }

    /// <summary>Three workers on one property, resigned 5 years + 1 day, 5 years − 1 day and exactly 5 years ago.</summary>
    private async Task<Three> ThreeResignedAsync(int propertyId)
    {
        var lastName = $"Ret{Guid.NewGuid():N}"[..12];
        var fiveYearsAgo = DateOnly.FromDateTime(ResignedWorkerRetention.ListedFrom());
        async Task<int> ResignedAsync(string firstName, DateOnly resignedAt)
        {
            var created = await Sut().CreateAsync(new WorkerSaveModel
            {
                FirstName = firstName, LastName = lastName, PhoneNumber = $"+453{Random.Shared.Next(1000000, 9999999)}",
                EmployeeNo = Guid.NewGuid().ToString("N")[..8], LanguageCode = "da", HireDate = new DateOnly(2015, 1, 1),
                PropertyIds = [propertyId], TagIds = []
            });
            Assert.That(created.Success, Is.True, created.Message);
            var resigned = await Sut().ResignAsync(created.Model.SiteId, new WorkerResignModel
            {
                ResignedAt = resignedAt, Reason = (short)WorkerResignReason.OwnRequest
            });
            Assert.That(resigned.Success, Is.True, resigned.Message);
            return created.Model.SiteId;
        }

        return new Three(lastName,
            await ResignedAsync("Hidden", fiveYearsAgo.AddDays(-1)),
            await ResignedAsync("Recent", fiveYearsAgo.AddDays(1)),
            await ResignedAsync("Boundary", fiveYearsAgo));
    }

    private async Task<List<int>> OldPageResignedAsync(Three three)
    {
        var result = await AdminService().IndexDeviceUser(new PropertyWorkersFiltrationModel
        {
            ShowResigned = true, PropertyIds = [], TagIds = [], RefreshAppVersions = false
        });
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model.Where(x => x.UserLastName == three.LastName).Select(x => x.SiteId).ToList();
    }

    private static void AssertListed(IEnumerable<int> listed, Three three)
    {
        var ids = listed.ToList();
        Assert.Multiple(() =>
        {
            Assert.That(ids, Does.Not.Contain(three.Hidden), "resigned 5 years + 1 day ago: hidden");
            Assert.That(ids, Does.Contain(three.Recent), "resigned 5 years - 1 day ago: listed");
            Assert.That(ids, Does.Contain(three.Boundary), "resigned exactly 5 years ago: still listed");
        });
    }

    [Test]
    public async Task OldPropertyWorkersPage_SwitchOff_ResignedListHidesOnlyThoseBeyondFiveYears()
    {
        var three = await ThreeResignedAsync((await PropertyAsync()).Id);

        AssertListed(await OldPageResignedAsync(three), three);
    }

    [Test]
    public async Task OldPropertyWorkersPage_SwitchOn_SameRule()
    {
        await SwitchOnAsync();
        var three = await ThreeResignedAsync((await PropertyAsync()).Id);

        AssertListed(await OldPageResignedAsync(three), three);
    }

    [Test]
    public async Task OldPropertyWorkersPage_ResignedWithoutDate_StaysListed()
    {
        var three = await ThreeResignedAsync((await PropertyAsync()).Id);
        // The old page stores "no date" as DateTime.MinValue; stored here as such a save leaves it.
        await MicrotingDbContext!.Workers.Where(w => w.SiteWorkers.Any(sw => sw.SiteId == three.Hidden))
            .ExecuteUpdateAsync(x => x.SetProperty(w => w.ResignedAtDate, (DateTime?)DateTime.MinValue));
        await MicrotingDbContext.Workers.Where(w => w.SiteWorkers.Any(sw => sw.SiteId == three.Recent))
            .ExecuteUpdateAsync(x => x.SetProperty(w => w.ResignedAtDate, (DateTime?)null));

        var listed = await OldPageResignedAsync(three);

        Assert.That(listed, Is.SupersetOf(new[] { three.Hidden, three.Recent }), "no date (MinValue or null): listed");
    }

    [Test]
    public async Task OldPropertyWorkersPage_ActiveList_IsUnchanged()
    {
        var three = await ThreeResignedAsync((await PropertyAsync()).Id);

        var active = await AdminService().IndexDeviceUser(new PropertyWorkersFiltrationModel
        {
            ShowResigned = false, PropertyIds = [], TagIds = [], RefreshAppVersions = false
        });

        Assert.That(active.Model.Where(x => x.UserLastName == three.LastName), Is.Empty, "resigned workers never are active");
    }

    [Test]
    public async Task ComplianceOphoerteTab_HidesBeyondFiveYears_AndTheCountLeavesThemOut()
    {
        await SwitchOnAsync();
        var before = (await Sut().IndexAsync(new WorkerListRequest { Tab = "resigned" })).Model.ResignedCount;
        var three = await ThreeResignedAsync((await PropertyAsync()).Id);

        var tab = await Sut().IndexAsync(new WorkerListRequest { Tab = "resigned", Search = three.LastName });

        AssertListed(tab.Model.Rows.Select(x => x.SiteId), three);
        Assert.That(tab.Model.ResignedCount, Is.EqualTo(before + 2), "only the two listed ones are counted");
    }

    [Test]
    public async Task ComplianceRehire_OfAHiddenWorker_IsNotFound()
    {
        await SwitchOnAsync();
        var three = await ThreeResignedAsync((await PropertyAsync()).Id);

        var e = await Assert.ThrowsAsync<ComplianceRequestException>(() => Sut().RehireAsync(three.Hidden));

        Assert.That(e!.ErrorKeys, Is.EqualTo(new[] { ComplianceWorkerErrors.NotFound }));
    }

    [Test]
    public async Task PropertiesAssignmentLists_HideBeyondFiveYears()
    {
        var property = await PropertyAsync();
        var three = await ThreeResignedAsync(property.Id);

        var full = await AdminService().GetPropertiesAssignment([property.Id]);
        var simple = await AdminService().GetSimplePropertiesAssignment([property.Id]);

        Assert.That(full.Success && simple.Success, Is.True, full.Message + simple.Message);
        AssertListed(full.Model.Select(x => x.SiteId), three);
        AssertListed(simple.Model.Select(x => x.SiteId), three);
    }

    [Test]
    public async Task KemiWorkerFilter_LeavesTheHiddenOneOut_ButItsNameStillResolves()
    {
        var three = await ThreeResignedAsync((await PropertyAsync()).Id);
        var directory = new ChemicalNameDirectory(BaseDbContext, LederTestData.CoreHelper(Core));
        int[] ids = [three.Hidden, three.Recent, three.Boundary];

        var unlisted = await new ListedWorkerFilter(LederTestData.CoreHelper(Core)).UnlistedSiteIdsAsync(ids);
        var names = await directory.WorkerNamesAsync(ids);

        Assert.Multiple(() =>
        {
            Assert.That(unlisted, Is.EquivalentTo(new[] { three.Hidden }));
            Assert.That(names.Keys, Is.EquivalentTo(ids), "a hidden worker's name still resolves by id");
            Assert.That(names[three.Hidden], Does.StartWith("Hidden"));
        });
    }

    [Test]
    public void Rule_Boundary_ExactlyFiveYearsIsListed_TheDayAfterIsNot()
    {
        var now = new DateTime(2026, 12, 29, 15, 30, 0, DateTimeKind.Utc);
        var listedFrom = ResignedWorkerRetention.ListedFrom(now);

        Assert.Multiple(() =>
        {
            Assert.That(listedFrom, Is.EqualTo(new DateTime(2021, 12, 29)));
            Assert.That(ResignedWorkerRetention.IsListed(true, new DateTime(2021, 12, 29), listedFrom), Is.True);
            Assert.That(ResignedWorkerRetention.IsListed(true, new DateTime(2021, 12, 28), listedFrom), Is.False);
            Assert.That(ResignedWorkerRetention.IsListed(true, null, listedFrom), Is.True, "no date: listed");
            Assert.That(ResignedWorkerRetention.IsListed(true, DateTime.MinValue, listedFrom), Is.True,
                "the old page's no date: listed");
            // 23:30 UTC on 28 Dec is already 29 Dec in Denmark: today is the Danish date.
            Assert.That(ResignedWorkerRetention.ListedFrom(new DateTime(2026, 12, 28, 23, 30, 0, DateTimeKind.Utc)),
                Is.EqualTo(new DateTime(2021, 12, 29)));
            Assert.That(ResignedWorkerRetention.IsListed(false, new DateTime(2000, 1, 1), listedFrom), Is.True,
                "an active worker is always listed");
        });
    }
}
