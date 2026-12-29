#nullable enable
using BackendConfiguration.Pn.Infrastructure.Models;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>Medarbejdere ▸ Oversigt (MM-1): the "Funktioner" icons that are on, in their order, and "n af 6".</summary>
[TestFixture]
public class WorkerListFunctionsTests
{
    [Test]
    public void FunctionsOf_ListsTheAppsWithAccess_InTheIconOrder()
    {
        var user = new DeviceUserModel
        {
            TimeApp = new AppInstallModel { HasAccess = true },
            ComplianceApp = new AppInstallModel { HasAccess = true },
            ChemistryApp = new AppInstallModel { HasAccess = true },
            ArchiveApp = new AppInstallModel { HasAccess = false }
        };

        Assert.That(ComplianceWorkersService.FunctionsOf(user), Is.EqualTo(new[]
        {
            WorkerListFunctions.Compliance, WorkerListFunctions.Chemical, WorkerListFunctions.TimeRegistration
        }));
    }

    [Test]
    public void FunctionsOf_AWorkerWithoutApps_IsEmpty_AndAMissingAppCountsAsOff()
    {
        var user = new DeviceUserModel { HalebidApp = null! };

        Assert.That(ComplianceWorkersService.FunctionsOf(user), Is.Empty);
    }

    [Test]
    public void TheRow_CountsTheFunctionsOnOutOfSix()
    {
        var row = new WorkerListRow { Functions = [WorkerListFunctions.Compliance, WorkerListFunctions.Adhoc] };

        Assert.Multiple(() =>
        {
            Assert.That(row.FunctionsOn, Is.EqualTo(2));
            Assert.That(row.FunctionsTotal, Is.EqualTo(6));
            Assert.That(WorkerListFunctions.All, Is.EqualTo(new[]
            {
                "compliance", "adhoc", "archive", "halebid", "chemical", "timeRegistration"
            }));
        });
    }
}
