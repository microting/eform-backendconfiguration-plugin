#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using WorkerRole = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.WorkerRole;

/// <summary>
/// P2: "Opret medarbejder" offers Dansk, Engelsk and Ukrainsk, and Medarbejdere filters on "Sprog". Opret with
/// Ukrainian stores the SDK's "uk-UA" on the worker's site, and the list's language filter keeps only that language.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceWorkersLanguageTests : LederWorkerTestBase
{
    private const string Ukrainian = "uk-UA";

    /// <summary>The default role Opret falls back to (EnsureCreated does not run the base migration's seed).</summary>
    [SetUp]
    public async Task SeedDefaultRole()
    {
        var db = BackendConfigurationPnDbContext!;
        if (await db.WorkerRoles.AnyAsync(x => x.Key == "employee"))
        {
            return;
        }

        await new WorkerRole
        {
            Key = "employee", Name = "employee", SortOrder = 5, IsLeader = false,
            CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(db);
    }

    private ComplianceWorkersService Sut()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        return new ComplianceWorkersService(AdminService(), BackendConfigurationPnDbContext!,
            LederTestData.CoreHelper(Core), ServiceCaller(ActorId, isAdmin: true), localization);
    }

    private static WorkerSaveModel Model(int propertyId, string languageCode) => new()
    {
        FirstName = "Olena",
        LastName = $"Kov{Guid.NewGuid():N}"[..12],
        PhoneNumber = $"+452{Random.Shared.Next(1000000, 9999999)}",
        EmployeeNo = Guid.NewGuid().ToString("N")[..8],
        LanguageCode = languageCode,
        HireDate = new DateOnly(2026, 12, 1),
        ReferencePeriodMonths = 4,
        PropertyIds = [propertyId],
        TagIds = []
    };

    private async Task<string> SiteLanguageCodeAsync(int siteId)
    {
        var languageId = await MicrotingDbContext!.Sites.AsNoTracking().Where(x => x.Id == siteId)
            .Select(x => x.LanguageId).SingleAsync();
        return await MicrotingDbContext.Languages.AsNoTracking().Where(x => x.Id == languageId)
            .Select(x => x.LanguageCode).SingleAsync();
    }

    [Test]
    public async Task Create_WithUkrainian_StoresUkUaOnTheSiteAndTheListShowsIt()
    {
        Assert.That(await MicrotingDbContext!.Languages.AnyAsync(x => x.LanguageCode == Ukrainian), Is.True,
            "the SDK seeds Ukrainian");
        var property = await PropertyAsync();

        var result = await Sut().CreateAsync(Model(property.Id, Ukrainian));

        Assert.That(result.Success, Is.True, result.Message);
        var siteId = result.Model.SiteId;
        var row = (await Sut().IndexAsync(new WorkerListRequest())).Model.Rows.Single(x => x.SiteId == siteId);
        Assert.Multiple(async () =>
        {
            Assert.That(await SiteLanguageCodeAsync(siteId), Is.EqualTo(Ukrainian));
            Assert.That(row.LanguageCode, Is.EqualTo(Ukrainian));
        });
    }

    [Test]
    public async Task Index_LanguageFilter_KeepsOnlyWorkersWithThatLanguage()
    {
        var property = await PropertyAsync();
        var ukrainian = await Sut().CreateAsync(Model(property.Id, Ukrainian));
        var danish = await Sut().CreateAsync(Model(property.Id, "da"));
        Assert.That(ukrainian.Success && danish.Success, Is.True, ukrainian.Message + danish.Message);

        var filtered = (await Sut().IndexAsync(new WorkerListRequest { LanguageCode = Ukrainian })).Model;
        var unfiltered = (await Sut().IndexAsync(new WorkerListRequest())).Model;

        var ids = filtered.Rows.Select(x => x.SiteId).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(ids, Does.Contain(ukrainian.Model.SiteId));
            Assert.That(ids, Does.Not.Contain(danish.Model.SiteId));
            Assert.That(filtered.Rows.Select(x => x.LanguageCode), Is.All.EqualTo(Ukrainian));
            Assert.That(filtered.ActiveCount, Is.EqualTo(unfiltered.ActiveCount), "the tab count ignores the filter");
        });
    }
}
