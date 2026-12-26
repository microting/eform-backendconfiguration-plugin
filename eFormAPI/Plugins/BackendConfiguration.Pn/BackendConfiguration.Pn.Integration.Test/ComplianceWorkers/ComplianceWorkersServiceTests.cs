#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using SdkWorker = Microting.eForm.Infrastructure.Data.Entities.Worker;
using WorkerProfile = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.WorkerProfile;
using WorkerRole = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.WorkerRole;
using AssignedSite = Microting.TimePlanningBase.Infrastructure.Data.Entities.AssignedSite;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere" (R9): Opret, Redigér, Ophør and Genansæt go through the shared device-user calls
/// and the property assignment, then write the worker's profile. Ophør and Genansæt leave the SDK worker and the
/// time-planning site agreeing, which is what the start-up sync copies from.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceWorkersServiceTests : LederWorkerTestBase
{
    /// <summary>
    /// The six roles a tenant gets from the base migration. The test schema is built by EnsureCreated, which does not
    /// run that migration, so the fixture writes them once.
    /// </summary>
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

    private ComplianceWorkersService Sut()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        return new ComplianceWorkersService(AdminService(), BackendConfigurationPnDbContext!,
            LederTestData.CoreHelper(Core), ServiceCaller(ActorId, isAdmin: true), localization);
    }

    private static string UniquePhone() => $"+452{Random.Shared.Next(1000000, 9999999)}";

    private static WorkerSaveModel Model(int propertyId, string firstName = "Mette", string? lastName = null) => new()
    {
        FirstName = firstName,
        LastName = lastName ?? $"Lund{Guid.NewGuid():N}"[..12],
        PhoneNumber = UniquePhone(),
        EmployeeNo = Guid.NewGuid().ToString("N")[..8],
        LanguageCode = "da",
        HireDate = new DateOnly(2026, 3, 1),
        ReferencePeriodMonths = 4,
        PropertyIds = [propertyId],
        TagIds = []
    };

    private Task<int> RoleIdAsync(string key) =>
        BackendConfigurationPnDbContext!.WorkerRoles.AsNoTracking().Where(x => x.Key == key).Select(x => x.Id)
            .SingleAsync();

    private Task<WorkerProfile> ProfileAsync(int siteId) =>
        BackendConfigurationPnDbContext!.WorkerProfiles.AsNoTracking().SingleAsync(x => x.SiteId == siteId);

    private Task<SdkWorker> SdkWorkerAsync(int siteId) =>
        MicrotingDbContext!.SiteWorkers.AsNoTracking().Where(x => x.SiteId == siteId).Select(x => x.Worker)
            .SingleAsync();

    private Task<AssignedSite> AssignedSiteAsync(int siteUid) =>
        TimePlanningPnDbContext!.AssignedSites.AsNoTracking()
            .SingleAsync(x => x.SiteId == siteUid && x.WorkflowState != Constants.WorkflowStates.Removed);

    private Task<List<int>> LivePropertyIdsAsync(int siteId) =>
        BackendConfigurationPnDbContext!.PropertyWorkers.AsNoTracking()
            .Where(x => x.WorkerId == siteId && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.PropertyId).OrderBy(x => x).ToListAsync();

    [Test]
    public async Task Create_WritesTheWorkerItsPropertyAndAProfileWithInitials()
    {
        var property = await PropertyAsync();
        var model = Model(property.Id, "Mette");
        model.RoleId = await RoleIdAsync("employee");

        var result = await Sut().CreateAsync(model);

        Assert.That(result.Success, Is.True, result.Message);
        var siteId = result.Model.SiteId;
        var profile = await ProfileAsync(siteId);
        var worker = await SdkWorkerAsync(siteId);
        Assert.Multiple(async () =>
        {
            Assert.That(worker.FirstName, Is.EqualTo("Mette"));
            Assert.That(worker.LastName, Is.EqualTo(model.LastName));
            Assert.That(await LivePropertyIdsAsync(siteId), Is.EqualTo(new[] { property.Id }));
            Assert.That(profile.Initials, Does.StartWith("ML"), "first letter of the first name, two of the last");
            Assert.That(profile.Initials, Has.Length.EqualTo(3));
            Assert.That(result.Model.Initials, Is.EqualTo(profile.Initials));
            Assert.That(profile.HireDate, Is.EqualTo(new DateOnly(2026, 3, 1)));
            Assert.That(profile.ReferencePeriodMonths, Is.EqualTo(4));
            Assert.That(profile.RoleId, Is.EqualTo(model.RoleId));
            Assert.That(result.Model.Warnings, Is.EqualTo(new[] { ComplianceWorkerErrors.NoGroup }),
                "no group chosen: a note, not a refusal");
        });
    }

    [Test]
    public async Task Create_WithoutRole_GetsTheEmployeeRole()
    {
        var property = await PropertyAsync();

        var result = await Sut().CreateAsync(Model(property.Id));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That((await ProfileAsync(result.Model.SiteId)).RoleId, Is.EqualTo(await RoleIdAsync("employee")));
    }

    [Test]
    public async Task Create_SameNameTwice_TheSecondGetsNumberedInitials()
    {
        var property = await PropertyAsync();
        // Two different names with the same base initials (the shared save refuses an identical name).
        var first = await Sut().CreateAsync(Model(property.Id, "Zara", $"Qu{Guid.NewGuid():N}"));
        var second = await Sut().CreateAsync(Model(property.Id, "Zara", $"Qu{Guid.NewGuid():N}"));

        Assert.That(first.Success && second.Success, Is.True, first.Message + second.Message);
        Assert.That(second.Model.Initials, Is.Not.EqualTo(first.Model.Initials));
        Assert.That(second.Model.Initials, Does.StartWith(first.Model.Initials![..2]));
    }

    [Test]
    public async Task Create_WithoutHireDate_IsRefusedAndWritesNoWorker()
    {
        var property = await PropertyAsync();
        var model = Model(property.Id);
        model.HireDate = null;

        var e = await Assert.ThrowsAsync<ComplianceRequestException>(() => Sut().CreateAsync(model));

        Assert.That(e!.ErrorKeys, Is.EqualTo(new[] { ComplianceWorkerErrors.HireDateRequired }));
        Assert.That(await MicrotingDbContext!.Workers.AsNoTracking().AnyAsync(x => x.LastName == model.LastName),
            Is.False);
    }

    [Test]
    public async Task Create_EmployeeNoOfAnotherActiveWorker_IsRefused()
    {
        var property = await PropertyAsync();
        var first = await Sut().CreateAsync(Model(property.Id));
        Assert.That(first.Success, Is.True, first.Message);
        var employeeNo = (await SdkWorkerAsync(first.Model.SiteId)).EmployeeNo;
        var model = Model(property.Id);
        model.EmployeeNo = employeeNo;

        var e = await Assert.ThrowsAsync<ComplianceRequestException>(() => Sut().CreateAsync(model));

        Assert.That(e!.ErrorKeys, Is.EqualTo(new[] { ComplianceWorkerErrors.EmployeeNoInUse }));
    }

    [Test]
    public async Task Update_ChangesTheViewsFields_MovesThePropertyAndKeepsTheInitials()
    {
        var property = await PropertyAsync();
        var otherProperty = await PropertyAsync();
        var model = Model(property.Id, "Mette");
        var created = await Sut().CreateAsync(model);
        Assert.That(created.Success, Is.True, created.Message);
        var siteId = created.Model.SiteId;
        model.LastName = $"Andersen{Guid.NewGuid():N}"[..14];
        model.PropertyIds = [otherProperty.Id];
        model.RoleId = await RoleIdAsync("section-manager");
        model.ReferencePeriodMonths = 12;

        var updated = await Sut().UpdateAsync(siteId, model);

        Assert.That(updated.Success, Is.True, updated.Message);
        var profile = await ProfileAsync(siteId);
        Assert.Multiple(async () =>
        {
            Assert.That((await SdkWorkerAsync(siteId)).LastName, Is.EqualTo(model.LastName));
            Assert.That(await LivePropertyIdsAsync(siteId), Is.EqualTo(new[] { otherProperty.Id }));
            Assert.That(profile.Initials, Is.EqualTo(created.Model.Initials), "a rename never changes the initials");
            Assert.That(profile.RoleId, Is.EqualTo(model.RoleId));
            Assert.That(profile.ReferencePeriodMonths, Is.EqualTo(12));
        });
    }

    [Test]
    public async Task Update_OfAWorkerMadeOnTheOldPage_CreatesItsProfileAndWarnsWithoutHireDate()
    {
        var property = await PropertyAsync();
        var legacy = await CreateWorkerAsync();
        await LinkAsync(property.Id, legacy.SiteId);
        var model = Model(property.Id, "Jane", legacy.LastName);
        model.HireDate = null;
        model.PhoneNumber = null;
        model.Email = legacy.Email;

        var updated = await Sut().UpdateAsync(legacy.SiteId, model);

        Assert.That(updated.Success, Is.True, updated.Message);
        Assert.That(updated.Model.Warnings, Does.Contain(ComplianceWorkerErrors.HireDateMissing));
        var profile = await ProfileAsync(legacy.SiteId);
        Assert.That(profile.Initials, Has.Length.EqualTo(3));
        Assert.That(profile.HireDate, Is.Null);
    }

    [Test]
    public async Task ResignThenRehire_WritesTheSdkWorkerAndTheTimePlanningSiteAlike()
    {
        var property = await PropertyAsync();
        var worker = await CreateWorkerAsync(timeRegistration: true);
        await LinkAsync(property.Id, worker.SiteId);
        var date = new DateOnly(2026, 11, 30);

        var resigned = await Sut().ResignAsync(worker.SiteId,
            new WorkerResignModel { ResignedAt = date, Reason = (short)WorkerResignReason.Other, ReasonText = " Flyttet " });

        Assert.That(resigned.Success, Is.True, resigned.Message);
        var sdk = await SdkWorkerAsync(worker.SiteId);
        var assignedSite = await AssignedSiteAsync(worker.SiteUid);
        var profile = await ProfileAsync(worker.SiteId);
        Assert.Multiple(() =>
        {
            Assert.That(sdk.Resigned, Is.True);
            Assert.That(assignedSite.Resigned, Is.EqualTo(sdk.Resigned), "the start-up sync finds them equal");
            Assert.That(sdk.ResignedAtDate, Is.EqualTo(date.ToDateTime(TimeOnly.MinValue)));
            Assert.That(assignedSite.ResignedAtDate, Is.EqualTo(sdk.ResignedAtDate));
            Assert.That(profile.ResignReason, Is.EqualTo((short)WorkerResignReason.Other));
            Assert.That(profile.ResignReasonText, Is.EqualTo("Flyttet"));
        });

        var rehired = await Sut().RehireAsync(worker.SiteId);

        Assert.That(rehired.Success, Is.True, rehired.Message);
        sdk = await SdkWorkerAsync(worker.SiteId);
        assignedSite = await AssignedSiteAsync(worker.SiteUid);
        profile = await ProfileAsync(worker.SiteId);
        Assert.Multiple(() =>
        {
            Assert.That(sdk.Resigned, Is.False);
            Assert.That(assignedSite.Resigned, Is.EqualTo(sdk.Resigned));
            Assert.That(profile.ResignReason, Is.Null);
            Assert.That(profile.ResignReasonText, Is.Null);
        });
    }

    [Test]
    public async Task Resign_WithoutAReason_ResignsAndStoresNoReason()
    {
        var property = await PropertyAsync();
        var worker = await CreateWorkerAsync();
        await LinkAsync(property.Id, worker.SiteId);

        var result = await Sut().ResignAsync(worker.SiteId, new WorkerResignModel { ResignedAt = new DateOnly(2026, 11, 30) });

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That((await SdkWorkerAsync(worker.SiteId)).Resigned, Is.True);
        var profile = await ProfileAsync(worker.SiteId);
        Assert.That(profile.ResignReason, Is.Null);
        Assert.That(profile.ResignReasonText, Is.Null);
    }

    [Test]
    public async Task Resign_OfAWorkerStillNamedOnAnActiveEvent_IsRefusedAndStoresNoReason()
    {
        var property = await PropertyAsync();
        var worker = await CreateWorkerAsync();
        await LinkAsync(property.Id, worker.SiteId);
        await ActiveEventNamingAsync(property.Id, worker.SiteId);

        var result = await Sut().ResignAsync(worker.SiteId,
            new WorkerResignModel { ResignedAt = new DateOnly(2026, 11, 30), Reason = (short)WorkerResignReason.Dismissed });

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Is.EqualTo("WorkerStillAssignedToEventsCannotResign"));
        Assert.That(await BackendConfigurationPnDbContext!.WorkerProfiles.AsNoTracking()
            .AnyAsync(x => x.SiteId == worker.SiteId && x.ResignReason != null), Is.False);
    }

    [Test]
    public async Task Index_ListsOneTabWithBothCountsAndFilters()
    {
        var property = await PropertyAsync();
        var lastName = $"Idx{Guid.NewGuid():N}"[..12];
        var model = Model(property.Id, "Ida", lastName);
        model.RoleId = await RoleIdAsync("apprentice");
        var active = await Sut().CreateAsync(model);
        var toResign = await Sut().CreateAsync(Model(property.Id, "Idun", lastName));
        Assert.That(active.Success && toResign.Success, Is.True, active.Message + toResign.Message);
        var resign = await Sut().ResignAsync(toResign.Model.SiteId,
            new WorkerResignModel { ResignedAt = new DateOnly(2026, 12, 1), Reason = (short)WorkerResignReason.Retirement });
        Assert.That(resign.Success, Is.True, resign.Message);

        var activeTab = await Sut().IndexAsync(new WorkerListRequest { Search = lastName });
        var resignedTab = await Sut().IndexAsync(new WorkerListRequest { Tab = "resigned", Search = lastName });
        var byRole = await Sut().IndexAsync(new WorkerListRequest { Search = lastName, RoleId = model.RoleId });
        var byOtherRole = await Sut().IndexAsync(new WorkerListRequest
        {
            Search = lastName, RoleId = await RoleIdAsync("owner")
        });

        var row = activeTab.Model.Rows.Single();
        var resignedRow = resignedTab.Model.Rows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(row.SiteId, Is.EqualTo(active.Model.SiteId));
            Assert.That(row.Initials, Is.EqualTo(active.Model.Initials));
            Assert.That(row.Properties.Select(x => x.Id), Is.EqualTo(new[] { property.Id }));
            Assert.That(row.HireDate, Is.EqualTo(new DateOnly(2026, 3, 1)));
            Assert.That(row.HireDateMissing, Is.False);
            Assert.That(row.FunctionsTotal, Is.EqualTo(6));
            Assert.That(activeTab.Model.ActiveCount, Is.GreaterThanOrEqualTo(1));
            Assert.That(activeTab.Model.ResignedCount, Is.GreaterThanOrEqualTo(1));
            Assert.That(resignedRow.SiteId, Is.EqualTo(toResign.Model.SiteId));
            Assert.That(resignedRow.ResignedAt, Is.EqualTo(new DateOnly(2026, 12, 1)));
            Assert.That(resignedRow.ResignReason, Is.EqualTo((short)WorkerResignReason.Retirement));
            Assert.That(byRole.Model.Rows.Select(x => x.SiteId), Is.EqualTo(new[] { active.Model.SiteId }));
            Assert.That(byOtherRole.Model.Rows, Is.Empty);
        });
    }

    [Test]
    public async Task Update_OfAnUnknownWorker_IsNotFound()
    {
        var e = await Assert.ThrowsAsync<ComplianceRequestException>(() =>
            Sut().UpdateAsync(int.MaxValue, Model(1)));

        Assert.That(e!.ErrorKeys, Is.EqualTo(new[] { ComplianceWorkerErrors.NotFound }));
    }
}
