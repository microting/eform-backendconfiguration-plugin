#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using System.Text;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using BackendConfiguration.Pn.Services.ComplianceWorkers.Import;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using WorkerRole = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.WorkerRole;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// N6 follow-up (R12): the dry run marks a row whose full name Opret would refuse ("TheEmployeeAlreadyExist"), so it is
/// not Klar and then fails at commit: a live worker of that name, or a row above it in the file. Copied set-up of
/// ComplianceWorkerImportTests (not edited); the namespace is part 8's, so PartEightTableGuard passes unedited.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceWorkerImportNameTests : LederWorkerTestBase
{
    private const string Header = "Fornavn;Efternavn;Mobilnummer;Ansættelsesdato;Rolle;Medarbejdergruppe;Ejendomme;48 t-periode";

    /// <summary>The roles of the base migration, which EnsureCreated does not run (as ComplianceWorkersServiceTests).</summary>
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

    private static string UniquePhone() => $"6{Random.Shared.Next(1000000, 9999999)}";

    private static byte[] Csv(params string[] rows) =>
        Encoding.UTF8.GetBytes(string.Join("\r\n", rows.Prepend(Header)) + "\r\n");

    private static string Line(string first, string last, string phone, string property) =>
        $"{first};{last};{phone};01-03-2026;;;{property};4";

    [Test]
    public async Task DryRun_MarksANameALiveWorkerHas_AndANameTwiceInTheFile()
    {
        var property = await PropertyAsync();
        var existing = await CreateWorkerAsync();
        var twice = NewLastName("Rusu");

        var result = await Sut().DryRunAsync("medarbejdere.csv", Csv(
            Line("jane", existing.LastName.ToUpperInvariant(), UniquePhone(), property.Name),
            Line("Ion", twice, UniquePhone(), property.Name),
            Line("Ion", twice, UniquePhone(), property.Name)));

        Assert.That(result.Success, Is.True, result.Message);
        var rows = result.Model.Rows;
        Assert.Multiple(() =>
        {
            Assert.That(rows.Select(x => x.Status), Is.EqualTo(new[]
            {
                WorkerImportStatuses.Error, WorkerImportStatuses.Ok, WorkerImportStatuses.Error
            }));
            Assert.That(rows[0].Issues.Select(x => x.Code), Does.Contain(WorkerImportIssueCodes.NameInUse),
                "the SDK compares names ignoring case");
            Assert.That(rows[2].Issues.Select(x => x.Code), Does.Contain(WorkerImportIssueCodes.NameTwiceInFile));
        });
    }

    [Test]
    public async Task Commit_CreatesNoWorkerForANameInUse()
    {
        var property = await PropertyAsync();
        var existing = await CreateWorkerAsync();
        var sites = await MicrotingDbContext!.Sites.CountAsync();

        var result = await Sut().CommitAsync("medarbejdere.csv", Csv(
            Line("Jane", existing.LastName, UniquePhone(), property.Name)));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model.ImportedCount, Is.Zero);
        Assert.That(await MicrotingDbContext.Sites.CountAsync(), Is.EqualTo(sites));
    }
}
