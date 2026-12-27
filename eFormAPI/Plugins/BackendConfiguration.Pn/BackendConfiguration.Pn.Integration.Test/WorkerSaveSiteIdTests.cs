#nullable enable
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using PnEntities = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// PropertyWorkers.WorkerId holds the SDK Site id. Saving a worker must find its property rows by its Site id, not
/// by its SDK Worker id: when the two differ, the Worker id can be another site's Site id, and the save then wrote
/// its Adhoc setting onto that site's rows and renamed that site's entry in the device-user select list.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class WorkerSaveSiteIdTests : LederWorkerTestBase
{
    [Test]
    public async Task UpdateDeviceUser_WorkerIdIsAnotherSitesId_UpdatesOnlyItsOwnPropertyRows()
    {
        var sdkDb = MicrotingDbContext!;

        // Sites run ahead of Workers, so the other site gets a Site id no Worker has yet.
        var maxId = Math.Max(await sdkDb.Sites.MaxAsync(x => (int?)x.Id) ?? 0,
            await sdkDb.Workers.MaxAsync(x => (int?)x.Id) ?? 0);
        await sdkDb.Database.ExecuteSqlRawAsync($"ALTER TABLE `Sites` AUTO_INCREMENT = {maxId + 100}");
        var other = await CreateWorkerAsync();

        // The next Worker gets the other site's Site id as its Worker id.
        await sdkDb.Database.ExecuteSqlRawAsync($"ALTER TABLE `Workers` AUTO_INCREMENT = {other.SiteId}");
        var saved = await CreateWorkerAsync();
        var savedWorkerId = await sdkDb.SiteWorkers.AsNoTracking()
            .Where(x => x.SiteId == saved.SiteId).Select(x => x.WorkerId).SingleAsync();
        Assert.That(savedWorkerId, Is.EqualTo(other.SiteId), "precondition: the Worker id is the other site's Site id");

        var group = await Core.EntityGroupCreate(Constants.FieldTypes.EntitySelect, $"Device users {Guid.NewGuid():N}",
            "", true, false);
        var savedItem = await Core.EntitySelectItemCreate(group.Id, $"Jane {saved.LastName}", 0, "1");
        var otherItem = await Core.EntitySelectItemCreate(group.Id, $"Jane {other.LastName}", 1, "2");
        var property = await PropertyAsync();
        property.EntitySelectListDeviceUsers = group.Id;
        await property.Update(BackendConfigurationPnDbContext!);
        var savedLink = await LinkWithItemAsync(property.Id, saved.SiteId, savedItem.Id);
        var otherLink = await LinkWithItemAsync(property.Id, other.SiteId, otherItem.Id);

        var newLastName = NewLastName("Renamed");
        var result = await BackendConfigurationAssignmentWorkerServiceHelper.UpdateDeviceUser(new DeviceUserModel
            {
                SiteMicrotingUid = saved.SiteUid, LanguageCode = "da", UserFirstName = "Jane",
                UserLastName = newLastName, WorkerEmail = saved.Email, WebAccessEnabled = true,
                TaskManagementEnabled = true, Tags = [], PinCode = "****", EmployeeNo = "",
                ResignedAtDate = DateTime.MinValue
            }, Core, ActorId, UserService, UserManager, BackendConfigurationPnDbContext!, TimePlanningPnDbContext!,
            BaseDbContext, TestContextLogger<WorkerSaveSiteIdTests>.Instance, ItemsPlanningPnDbContext!, null, null,
            Admin);

        Assert.That(result.Success, Is.True, result.Message);
        var links = await BackendConfigurationPnDbContext!.PropertyWorkers.AsNoTracking()
            .Where(x => x.PropertyId == property.Id).ToDictionaryAsync(x => x.Id);
        var items = await sdkDb.EntityItems.AsNoTracking()
            .Where(x => x.EntityGroupId == group.Id).ToDictionaryAsync(x => x.Id);
        Assert.Multiple(() =>
        {
            Assert.That(links[savedLink.Id].TaskManagementEnabled, Is.True, "the saved worker's own row is updated");
            Assert.That(items[savedItem.Id].Name, Is.EqualTo($"Jane {newLastName}"),
                "the saved worker's own select-list entry is renamed");
            Assert.That(links[otherLink.Id].TaskManagementEnabled, Is.False, "the other site's row is untouched");
            Assert.That(items[otherItem.Id].Name, Is.EqualTo($"Jane {other.LastName}"),
                "the other site's select-list entry keeps its name");
        });
    }

    private async Task<PnEntities.PropertyWorker> LinkWithItemAsync(int propertyId, int siteId, int entityItemId)
    {
        var link = await LinkAsync(propertyId, siteId);
        link.EntityItemId = entityItemId;
        await link.Update(BackendConfigurationPnDbContext!);
        return link;
    }
}
