#nullable enable
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models;
using Microsoft.EntityFrameworkCore;
using PnEntities = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// PropertyWorkers.WorkerId holds the SDK Site id. The simplified worker save (PIN code and employee number) must find
/// its property rows by the Site id, not by the SDK Worker id: when the two differ, the Worker id can be another
/// site's Site id, and the save then wrote its PIN code and employee number onto that site's rows.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class WorkerSimplifiedSaveSiteIdTests : LederWorkerTestBase
{
    [Test]
    public async Task UpdateSimplifiedDeviceUser_WorkerIdIsAnotherSitesId_UpdatesOnlyItsOwnPropertyRows()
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

        var property = await PropertyAsync();
        var savedLink = await LinkWithPinAsync(property.Id, saved.SiteId, "1111", "E-1");
        var otherLink = await LinkWithPinAsync(property.Id, other.SiteId, "2222", "E-2");

        var result = await BackendConfigurationAssignmentWorkerServiceHelper.UpdateSimplifiedDeviceUser(
            new SimpleDeviceUserModel { SiteMicrotingUid = saved.SiteUid, PinCode = "9999", EmployeeNo = "E-9" },
            Core, ActorId, BackendConfigurationPnDbContext!, TimePlanningPnDbContext!);

        Assert.That(result.Success, Is.True, result.Message);
        var links = await BackendConfigurationPnDbContext!.PropertyWorkers.AsNoTracking()
            .Where(x => x.PropertyId == property.Id).ToDictionaryAsync(x => x.Id);
        Assert.Multiple(() =>
        {
            Assert.That(links[savedLink.Id].PinCode, Is.EqualTo("9999"), "the saved worker's own row gets the PIN code");
            Assert.That(links[savedLink.Id].EmployeeNo, Is.EqualTo("E-9"),
                "the saved worker's own row gets the employee number");
            Assert.That(links[otherLink.Id].PinCode, Is.EqualTo("2222"), "the other site's PIN code is untouched");
            Assert.That(links[otherLink.Id].EmployeeNo, Is.EqualTo("E-2"),
                "the other site's employee number is untouched");
        });
    }

    private async Task<PnEntities.PropertyWorker> LinkWithPinAsync(int propertyId, int siteId, string pinCode,
        string employeeNo)
    {
        var link = await LinkAsync(propertyId, siteId);
        link.PinCode = pinCode;
        link.EmployeeNo = employeeNo;
        await link.Update(BackendConfigurationPnDbContext!);
        return link;
    }
}
