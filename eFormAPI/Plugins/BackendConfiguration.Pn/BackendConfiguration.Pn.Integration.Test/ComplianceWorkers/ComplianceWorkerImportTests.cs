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
/// "Compliance (ny)" › "Medarbejdere" › "Importér medarbejdere" (N6): the dry run writes nothing; the commit creates every
/// row that is still Klar through R9's Opret (and so R13's shared assign service); a missing group is a warning (M8); a
/// known mobile is skipped. The namespace is part 8's, so PartEightTableGuard passes unedited.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceWorkerImportTests : LederWorkerTestBase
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

    /// <summary>8 Danish digits no other test uses (the 6x range).</summary>
    private static string UniquePhone() => $"6{Random.Shared.Next(1000000, 9999999)}";

    private static byte[] Csv(params string[] rows) =>
        Encoding.UTF8.GetBytes(string.Join("\r\n", rows.Prepend(Header)) + "\r\n");

    /// <summary>A unique last name: the SDK refuses a second worker with the same full name, and the fixtures share a DB.</summary>
    private static string Line(string first, string last, string phone, string property, string group = "",
        string role = "", string hire = "01-03-2026", string period = "4") =>
        $"{first};{NewLastName(last)};{phone};{hire};{role};{group};{property};{period}";

    private async Task<(int Sites, int Workers, int PropertyWorkers, int Profiles, int AssignedSites)> CountsAsync() =>
        (await MicrotingDbContext!.Sites.CountAsync(), await MicrotingDbContext.Workers.CountAsync(),
            await BackendConfigurationPnDbContext!.PropertyWorkers.CountAsync(),
            await BackendConfigurationPnDbContext.WorkerProfiles.CountAsync(),
            await TimePlanningPnDbContext!.AssignedSites.CountAsync());

    private Task<int?> SiteIdByPhoneAsync(string e164) =>
        MicrotingDbContext!.Workers.AsNoTracking()
            .Where(x => x.PhoneNumber == e164 && x.WorkflowState != Constants.WorkflowStates.Removed)
            .SelectMany(x => x.SiteWorkers.Select(s => (int?)s.SiteId)).FirstOrDefaultAsync();

    private Task<List<int>> LivePropertyIdsAsync(int siteId) =>
        BackendConfigurationPnDbContext!.PropertyWorkers.AsNoTracking()
            .Where(x => x.WorkerId == siteId && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.PropertyId).ToListAsync();

    private Task<List<int>> TagIdsAsync(int siteId) =>
        MicrotingDbContext!.SiteTags.AsNoTracking()
            .Where(x => x.SiteId == siteId && x.TagId != null && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.TagId!.Value).ToListAsync();

    private async Task<string> TagNameAsync(int tagId) =>
        (await MicrotingDbContext!.Tags.AsNoTracking().SingleAsync(x => x.Id == tagId)).Name!;

    [Test]
    public async Task DryRun_WritesNothing_AndAnswersEveryRowsStatus()
    {
        var property = await PropertyAsync();
        var before = await CountsAsync();

        var result = await Sut().DryRunAsync("medarbejdere.csv", Csv(
            Line("Mette", "Lund", UniquePhone(), property.Name),
            Line("", "Rusu", UniquePhone(), property.Name),
            Line("Ion", "Rusu", "4433", "Ingen sådan ejendom")));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model.Rows.Select(x => x.Status), Is.EqualTo(new[]
        {
            WorkerImportStatuses.Ok, WorkerImportStatuses.Error, WorkerImportStatuses.Error
        }));
        Assert.That(result.Model.Rows[0].Issues.Single().Code, Is.EqualTo(ComplianceWorkerErrors.NoGroup),
            "no group is a warning (M8)");
        Assert.That(await CountsAsync(), Is.EqualTo(before), "the dry run writes nothing");
    }

    [Test]
    public async Task Commit_CreatesEveryKlarRowThroughOpret_AndSkipsTheOthers()
    {
        var property = await PropertyAsync();
        var group = await SdkTagAsync("N6 Malkning");
        var groupName = await TagNameAsync(group);
        string withGroup = UniquePhone(), withoutGroup = UniquePhone();

        var result = await Sut().CommitAsync("medarbejdere.csv", Csv(
            Line("Mette", "Lund", withGroup, property.Name, groupName, role: "apprentice", period: "12"),
            Line("Ion", "Rusu", withoutGroup, property.Name),
            Line("Per", "Dal", UniquePhone(), property.Name, hire: "")));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model.ImportedCount, Is.EqualTo(2), string.Join(" | ", result.Model.Results.Select(x => x.Message)));
        Assert.That(result.Model.Results.Select(x => x.Outcome), Is.EqualTo(new[]
        {
            WorkerImportOutcomes.Imported, WorkerImportOutcomes.Imported, WorkerImportOutcomes.Skipped
        }));
        var first = (await SiteIdByPhoneAsync("+45" + withGroup))!.Value;
        var second = (await SiteIdByPhoneAsync("+45" + withoutGroup))!.Value;
        var profile = await BackendConfigurationPnDbContext!.WorkerProfiles.AsNoTracking().SingleAsync(x => x.SiteId == first);
        var apprentice = await BackendConfigurationPnDbContext.WorkerRoles.AsNoTracking().SingleAsync(x => x.Key == "apprentice");
        Assert.Multiple(async () =>
        {
            Assert.That(result.Model.Results[0].SiteId, Is.EqualTo(first));
            Assert.That(await LivePropertyIdsAsync(first), Is.EqualTo(new[] { property.Id }));
            Assert.That(await LivePropertyIdsAsync(second), Is.EqualTo(new[] { property.Id }));
            Assert.That(await TagIdsAsync(first), Is.EqualTo(new[] { group }));
            Assert.That(await TagIdsAsync(second), Is.Empty, "imported without a group (M8)");
            Assert.That(profile.Initials, Does.StartWith("ML"));
            Assert.That(profile.HireDate, Is.EqualTo(new DateOnly(2026, 3, 1)));
            Assert.That(profile.ReferencePeriodMonths, Is.EqualTo(12));
            Assert.That(profile.RoleId, Is.EqualTo(apprentice.Id));
            Assert.That(await BackendConfigurationPnDbContext.WorkerProfiles.AnyAsync(x => x.SiteId == second), Is.True);
        });
    }

    [Test]
    public async Task Commit_TheSameFileTwice_ImportsOnce()
    {
        var property = await PropertyAsync();
        var phone = UniquePhone();
        var file = Csv(Line("Mette", "Lund", phone, property.Name));

        var first = await Sut().CommitAsync("medarbejdere.csv", file);
        var dryRun = await Sut().DryRunAsync("medarbejdere.csv", file);
        var second = await Sut().CommitAsync("medarbejdere.csv", file);

        Assert.That(first.Model.ImportedCount, Is.EqualTo(1), first.Model.Results.Single().Message);
        Assert.That(dryRun.Model.Rows.Single().Status, Is.EqualTo(WorkerImportStatuses.Exists));
        Assert.That(second.Model.ImportedCount, Is.EqualTo(0));
        Assert.That(second.Model.Results.Single().Outcome, Is.EqualTo(WorkerImportOutcomes.Skipped));
        Assert.That(await MicrotingDbContext!.Workers.CountAsync(x => x.PhoneNumber == "+45" + phone), Is.EqualTo(1));
    }

    [Test]
    public async Task Commit_ChecksAgain_ARowWhosePropertyWasRemovedIsNotImported()
    {
        var kept = await PropertyAsync();
        var removed = await PropertyAsync();
        string keptPhone = UniquePhone(), removedPhone = UniquePhone();
        var file = Csv(Line("Mette", "Lund", keptPhone, kept.Name), Line("Ion", "Rusu", removedPhone, removed.Name));
        var dryRun = await Sut().DryRunAsync("medarbejdere.csv", file);
        await removed.Delete(BackendConfigurationPnDbContext!);

        var result = await Sut().CommitAsync("medarbejdere.csv", file);

        Assert.That(dryRun.Model.Rows.Select(x => x.Status), Is.All.EqualTo(WorkerImportStatuses.Ok));
        Assert.That(result.Model.Results.Select(x => x.Outcome), Is.EqualTo(new[]
        {
            WorkerImportOutcomes.Imported, WorkerImportOutcomes.Skipped
        }));
        Assert.That(await SiteIdByPhoneAsync("+45" + removedPhone), Is.Null);
    }

    [Test]
    public async Task UnknownGroup_IsAWarning_AndMatchesOnceTheGroupExists()
    {
        var property = await PropertyAsync();
        var name = $"N6 Gylle {Guid.NewGuid():N}";
        var file = Csv(Line("Mette", "Lund", UniquePhone(), property.Name, name));

        var before = await Sut().DryRunAsync("medarbejdere.csv", file);
        await MicrotingDbContext!.Tags.AddAsync(new Microting.eForm.Infrastructure.Data.Entities.Tag
        {
            Name = name, WorkflowState = Constants.WorkflowStates.Created
        });
        await MicrotingDbContext.SaveChangesAsync();
        var after = await Sut().DryRunAsync("medarbejdere.csv", file);

        Assert.That(before.Model.Rows.Single().Status, Is.EqualTo(WorkerImportStatuses.Ok));
        Assert.That(before.Model.Rows.Single().Issues.Single().Code, Is.EqualTo(WorkerImportIssueCodes.GroupNotFound));
        Assert.That(before.Model.Rows.Single().Issues.Single().Value, Is.EqualTo(name));
        Assert.That(after.Model.Rows.Single().Issues, Is.Empty);
    }

    [Test]
    public async Task MissingColumn_IsRefused_WithItsName()
    {
        var result = await Sut().DryRunAsync("medarbejdere.csv", Encoding.UTF8.GetBytes("Fornavn;Efternavn\r\nA;B\r\n"));

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Is.EqualTo(WorkerImportErrors.MissingColumns));
    }
}
