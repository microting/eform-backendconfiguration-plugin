#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using System.Text;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using BackendConfiguration.Pn.Services.ComplianceWorkers.Import;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using WorkerRole = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.WorkerRole;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// N6, open question 1 answered B: a row with "Timeregistrering = Ja" gets time registration switched on after Opret,
/// through the old page's save (UpdateDeviceUser), so the worker also has its TimePlanning site; "Nej" leaves it off.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceWorkerImportTimeRegistrationTests : LederWorkerTestBase
{
    private const string Header =
        "Fornavn;Efternavn;Mobilnummer;Ansættelsesdato;Medarbejdergruppe;Ejendomme;Timeregistrering";

    /// <summary>The roles of the base migration, which EnsureCreated does not run.</summary>
    [SetUp]
    public async Task SeedRoles()
    {
        var db = BackendConfigurationPnDbContext!;
        if (await db.WorkerRoles.AnyAsync())
        {
            return;
        }

        string[] keys = ["owner", "production-manager", "operations-manager", "section-manager", "employee", "apprentice"];
        for (var i = 0; i < keys.Length; i++)
        {
            await new WorkerRole
            {
                Key = keys[i], Name = keys[i], SortOrder = i + 1, IsLeader = i < 4,
                CreatedByUserId = ActorId, UpdatedByUserId = ActorId
            }.Create(db);
        }
    }

    private ComplianceWorkerImportService Sut()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        localization.GetString(Arg.Any<string>(), Arg.Any<object[]>()).Returns(ci => ci.ArgAt<string>(0));
        var workers = new ComplianceWorkersService(AdminService(), BackendConfigurationPnDbContext!,
            LederTestData.CoreHelper(Core), ServiceCaller(ActorId, isAdmin: true), localization);
        return new ComplianceWorkerImportService(workers, BackendConfigurationPnDbContext!,
            LederTestData.CoreHelper(Core), localization, TestContextLogger<ComplianceWorkerImportService>.Instance);
    }

    /// <summary>8 Danish digits in the 5x range, which no other import test uses.</summary>
    private static string UniquePhone() => $"5{Random.Shared.Next(1000000, 9999999)}";

    private async Task<(int SiteId, int SiteUid)> ImportOneAsync(string timeRegistration)
    {
        var property = await PropertyAsync();
        var group = await SdkTagAsync("N6 Tid");
        var groupName = (await MicrotingDbContext!.Tags.AsNoTracking().SingleAsync(x => x.Id == group)).Name;
        var file = Encoding.UTF8.GetBytes(
            $"{Header}\r\nMette;{NewLastName("Lund")};{UniquePhone()};01-03-2026;{groupName};{property.Name};{timeRegistration}\r\n");

        var result = await Sut().CommitAsync("medarbejdere.csv", file);

        Assert.That(result.Success, Is.True, result.Message);
        var row = result.Model.Results.Single();
        Assert.That(row.Outcome, Is.EqualTo(WorkerImportOutcomes.Imported), row.Message);
        var site = await MicrotingDbContext!.Sites.AsNoTracking().SingleAsync(x => x.Id == row.SiteId);
        return (site.Id, (int)site.MicrotingUid!);
    }

    private Task<bool> HasTimePlanningSiteAsync(int siteUid) =>
        TimePlanningPnDbContext!.AssignedSites.AsNoTracking()
            .AnyAsync(x => x.SiteId == siteUid && x.WorkflowState != Constants.WorkflowStates.Removed);

    [Test]
    public async Task Ja_EndsWithTimeRegistrationOn_AndATimePlanningSite()
    {
        var (siteId, siteUid) = await ImportOneAsync("Ja");

        var listed = (await ListAsync()).Single(x => x.SiteId == siteId);
        Assert.That(listed.TimeRegistrationEnabled, Is.True);
        Assert.That(await HasTimePlanningSiteAsync(siteUid), Is.True);
    }

    [Test]
    public async Task Nej_EndsWithTimeRegistrationOff()
    {
        var (siteId, siteUid) = await ImportOneAsync("Nej");

        var listed = (await ListAsync()).Single(x => x.SiteId == siteId);
        Assert.That(listed.TimeRegistrationEnabled, Is.Not.True);
        Assert.That(await HasTimePlanningSiteAsync(siteUid), Is.False);
    }
}
