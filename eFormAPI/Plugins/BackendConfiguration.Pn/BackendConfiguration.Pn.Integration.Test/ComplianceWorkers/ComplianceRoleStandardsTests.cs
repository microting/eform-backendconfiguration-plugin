#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using System.Diagnostics;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceRoleRights;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.CalendarAssignmentReconciliation;
using BackendConfiguration.Pn.Services.ChemicalInventoryService;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceRoleRights;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// R17b (spec 2026-12-27-compliance-r17-role-rights-design.md): role standards as a live fallback. Turning the
/// Rolle-rettigheder switch on applies the gains the preview listed and takes nothing away; a role save moves the
/// functions without an own choice and keeps own choices and flags changed elsewhere; Opsætning stores and deletes own
/// choices; with the switch off nothing reads the own choices. In the part 8 namespace because it writes
/// WorkerProfiles (PartEightTableGuard). Every test starts with the module on and the switch off.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceRoleStandardsTests : LederWorkerTestBase
{
    private const string Adhoc = WorkerFunctionNames.Adhoc;
    private const string Archive = WorkerFunctionNames.Archive;
    private const string Chemical = WorkerFunctionNames.Chemical;

    private BackendConfigurationPnDbContext Db => BackendConfigurationPnDbContext!;

    [SetUp]
    public async Task ArrangeTenant()
    {
        // The six roles the base migration seeds (EnsureCreated does not run it).
        if (!await Db.WorkerRoles.AnyAsync())
        {
            string[] keys = ["owner", "production-manager", "operations-manager", "section-manager", "employee", "apprentice"];
            for (var i = 0; i < keys.Length; i++)
            {
                await new WorkerRole
                {
                    Key = keys[i], Name = keys[i], SortOrder = i + 1, IsLeader = i < 4,
                    CreatedByUserId = ActorId, UpdatedByUserId = ActorId
                }.Create(Db);
            }
        }

        await Db.PluginConfigurationValues
            .Where(x => x.Name == ComplianceModuleSwitch.SettingName || x.Name == ComplianceRoleRightsSwitch.SettingName)
            .ExecuteDeleteAsync();
        Db.PluginConfigurationValues.Add(new PluginConfigurationValue
            { Name = ComplianceModuleSwitch.SettingName, Value = "true" });
        await Db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ the services, as the plugin wires them

    private IBackendConfigurationLocalizationService Localization()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        localization.GetString(Arg.Any<string>(), Arg.Any<object[]>())
            .Returns(ci => ci.ArgAt<string>(0) + ":" + string.Join("|", ci.ArgAt<object[]>(1)));
        return localization;
    }

    private ChemicalInventoryService Chemicals() => new(Db, new ChemicalPermissionService(Db),
        Substitute.For<IChemicalRegisterReader>(), Substitute.For<IChemicalNameDirectory>(),
        Substitute.For<IAdhocPhotoStorage>(), Substitute.For<IChemicalBaseClient>(), TimeProvider.System,
        new SharedAreaWriter(Db, new TailBitePropertyLock(Db)));

    private ComplianceRoleStandardsSync Standards() => new(AdminService(), Chemicals(), Db,
        ServiceCaller(ActorId, isAdmin: true), Localization(), LederTestData.CoreHelper(Core), TimePlanningPnDbContext!,
        TestContextLogger<ComplianceRoleStandardsSync>.Instance);

    private ComplianceWorkersService Saves(ComplianceRoleStandardsSync? standards = null) => new(AdminService(), Db,
        LederTestData.CoreHelper(Core), ServiceCaller(ActorId, isAdmin: true), Localization(), standards ?? Standards(),
        BaseDbContext);

    private ComplianceWorkerCoverageService Coverage(ComplianceRoleStandardsSync? standards = null) => new(
        Saves(standards), AdminService(), Db,
        LederTestData.CoreHelper(Core), new WorkerTagMembershipService(LederTestData.CoreHelper(Core), Db),
        Substitute.For<ICalendarAssignmentReconciliationService>(), Localization(),
        TestContextLogger<ComplianceWorkerCoverageService>.Instance);

    private ComplianceWorkerFunctionsService Functions() => new(AdminService(), Coverage(), Chemicals(), Db,
        ServiceCaller(ActorId, isAdmin: true), Localization(), LederTestData.CoreHelper(Core), TimePlanningPnDbContext!);

    private ComplianceRoleRightsService RoleRights() => new(AdminService(), Db, Standards());

    // ------------------------------------------------------------------ arrange and read

    private Task<int> RoleIdAsync(string key) =>
        Db.WorkerRoles.AsNoTracking().Where(x => x.Key == key).Select(x => x.Id).SingleAsync();

    /// <summary>A worker with a web login (Arkiv may be given), on a new property unless told not, with a role.</summary>
    private async Task<(Worker Worker, int PropertyId)> RoleWorkerAsync(string roleKey, bool onProperty = true,
        bool archive = false)
    {
        var worker = await CreateWorkerAsync(archive: archive);
        var propertyId = 0;
        if (onProperty)
        {
            propertyId = (await PropertyAsync()).Id;
            await LinkAsync(propertyId, worker.SiteId);
        }

        await new WorkerProfile
        {
            SiteId = worker.SiteId, RoleId = await RoleIdAsync(roleKey), CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(Db);
        return (worker, propertyId);
    }

    private async Task<WorkerFunctionsRow> RowAsync(Worker w)
    {
        var index = await Functions().IndexAsync();
        Assert.That(index.Success, Is.True, index.Message);
        return index.Model.Rows.Single(x => x.SiteId == w.SiteId);
    }

    private static Dictionary<string, bool> Flags(WorkerFunctionsRow row) => new()
    {
        [Adhoc] = row.Adhoc, [Archive] = row.Archive, [Chemical] = row.Chemical
    };

    private static string Show(IReadOnlyDictionary<string, bool> flags) =>
        string.Join(", ", flags.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}"));

    private Task<Dictionary<string, bool>> ChoicesAsync(Worker w) =>
        Db.WorkerFunctionChoices.AsNoTracking()
            .Where(x => x.SiteId == w.SiteId && x.WorkflowState != Constants.WorkflowStates.Removed)
            .ToDictionaryAsync(x => x.Function, x => x.Enabled);

    private async Task<RoleStandardsSyncResult> SwitchOnAsync()
    {
        var result = await RoleRights().SetAsync(true);
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private async Task<WorkerFunctionsApplyResult> ApplyAsync(Worker w, string fn, bool value)
    {
        var result = await Functions().ApplyAsync(new WorkerFunctionsApplyModel
            { Changes = [new WorkerFunctionChange { SiteId = w.SiteId, Fn = fn, Value = value }] });
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    /// <summary>Redigér with a new role (through R10's coverage, as the controller calls it), other fields unchanged.</summary>
    private async Task<WorkerSaveResultModel> RedigerAsync(Worker w, int propertyId, string roleKey)
    {
        var result = await Coverage().UpdateAsync(w.SiteId, await SaveModelAsync(w, propertyId, roleKey));
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private async Task<WorkerSaveModel> SaveModelAsync(Worker w, int propertyId, string roleKey) => new()
    {
        FirstName = "Jane", LastName = w.LastName, Email = w.Email, LanguageCode = "da",
        EmployeeNo = Guid.NewGuid().ToString("N")[..8], PropertyIds = [propertyId],
        TagIds = await StoredTagIdsAsync(w), RoleId = await RoleIdAsync(roleKey)
    };

    /// <summary>A Redigér whose role save fails inside its transaction, right before the commit.</summary>
    private async Task FailingRedigerAsync(Worker w, int propertyId, string roleKey)
    {
        var faulty = Standards();
        faulty.BeforeRoleCommitForTests = () => throw new InvalidOperationException("injected before the commit");
        var model = await SaveModelAsync(w, propertyId, roleKey);
        var thrown = false;
        try
        {
            await Coverage(faulty).UpdateAsync(w.SiteId, model);
        }
        catch (InvalidOperationException e) when (e.Message == "injected before the commit")
        {
            thrown = true;
        }

        Assert.That(thrown, Is.True, "the save failed");
        Db.ChangeTracker.Clear();
    }

    private async Task<string?> RoleKeyAsync(Worker w) =>
        await Db.WorkerProfiles.AsNoTracking().Where(x => x.SiteId == w.SiteId)
            .Join(Db.WorkerRoles.AsNoTracking(), x => x.RoleId, r => r.Id, (_, r) => r.Key).SingleOrDefaultAsync();

    // ------------------------------------------------------------------ switch-on (R17-switchon A)

    [Test]
    public async Task SwitchOn_ThePreviewListsExactlyTheGains_TheSwitchOnWritesThem_AndNothingIsTakenAway()
    {
        var (owner, _) = await RoleWorkerAsync("owner");
        var (employee, _) = await RoleWorkerAsync("employee", archive: true);
        var (noProperty, _) = await RoleWorkerAsync("employee", onProperty: false);
        var withoutRole = await CreateWorkerAsync();
        await LinkAsync((await PropertyAsync()).Id, withoutRole.SiteId);

        var preview = await RoleRights().PreviewAsync();
        Assert.That(preview.Success, Is.True, preview.Message);
        var listed = preview.Model.Workers.ToDictionary(x => x.SiteId);
        Assert.Multiple(() =>
        {
            Assert.That(listed[owner.SiteId].Gains,
                Is.EquivalentTo(new[] { RoleRightsGains.AppLeader, Adhoc, Archive, Chemical }));
            Assert.That(listed[employee.SiteId].Gains, Is.EqualTo(new[] { Adhoc }), "Arkiv is on already");
            Assert.That(listed[noProperty.SiteId].Gains, Is.Empty);
            Assert.That(listed[noProperty.SiteId].Refused.Select(x => x.Fn), Is.EqualTo(new[] { Adhoc }),
                "Adhoc needs a property: refused, listed");
            Assert.That(listed.ContainsKey(withoutRole.SiteId), Is.False, "no role, no standard");
            Assert.That(preview.Model.KeepCount, Is.GreaterThanOrEqualTo(1), "the employee keeps Arkiv");
        });
        Assert.That(await Db.WorkerFunctionChoices.AnyAsync(x => x.SiteId == owner.SiteId), Is.False,
            "the preview writes nothing");

        var result = await SwitchOnAsync();

        Assert.That(await ComplianceRoleRightsSwitch.IsEnabledAsync(Db), Is.True);
        string[] Applied(Worker w) => result.Applied.Where(x => x.SiteId == w.SiteId).Select(x => x.Fn).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(Applied(owner), Is.EquivalentTo(listed[owner.SiteId].Gains.Except([RoleRightsGains.AppLeader])),
                "the switch-on writes exactly what the preview listed");
            Assert.That(Applied(employee), Is.EquivalentTo(listed[employee.SiteId].Gains));
            Assert.That(result.Refused.Where(x => x.SiteId == noProperty.SiteId).Select(x => x.Fn),
                Is.EqualTo(new[] { Adhoc }));
        });

        Assert.That(Flags(await RowAsync(owner)).Values, Is.All.True);
        var employeeRow = await RowAsync(employee);
        Assert.Multiple(() =>
        {
            Assert.That(employeeRow.Adhoc, Is.True, "the gain");
            Assert.That(employeeRow.Archive, Is.True, "nobody loses a right");
            Assert.That(employeeRow.Chemical, Is.False);
            Assert.That(employeeRow.RoleStandard, Is.EqualTo(new[] { Adhoc }));
            Assert.That(employeeRow.OwnChoice, Is.EqualTo(new[] { Archive }));
        });
        Assert.That(await ChoicesAsync(owner), Is.Empty, "the owner follows the standard");
        Assert.That(await ChoicesAsync(employee), Is.EqualTo(new Dictionary<string, bool> { [Archive] = true }),
            "a flag on where the standard is off becomes an own choice");
        Assert.That(await ChoicesAsync(noProperty), Is.EqualTo(new Dictionary<string, bool> { [Adhoc] = false }),
            "a refused gain is stored as an own choice");
        Assert.That(await ChoicesAsync(withoutRole), Is.Empty);
        Assert.That((await RowAsync(withoutRole)).RoleStandard, Is.Null, "no role shows nothing extra");
    }

    [Test]
    public async Task SwitchOff_EndsNothingOnTheFlags_AndHidesTheStandards()
    {
        var (employee, _) = await RoleWorkerAsync("employee");
        await SwitchOnAsync();
        Assert.That((await RowAsync(employee)).Adhoc, Is.True);

        var off = await RoleRights().SetAsync(false);

        Assert.That(off.Success, Is.True, off.Message);
        var row = await RowAsync(employee);
        Assert.That(row.Adhoc, Is.True, "the flags keep their values; nothing is written back");
        Assert.That(row.RoleStandard, Is.Null);
        Assert.That(row.OwnChoice, Is.Empty);
    }

    // ------------------------------------------------------------------ a role change

    [Test]
    public async Task RoleChange_MovesTheFunctionsWithoutOwnChoice_KeepsOwnChoices_AndKeepsAFlagChangedElsewhere()
    {
        var (worker, propertyId) = await RoleWorkerAsync("employee");
        await SwitchOnAsync();
        // Opsætning: Kemi on is an own choice (the employee standard has no Kemi).
        Assert.That((await ApplyAsync(worker, Chemical, true)).Refused, Is.Empty);
        // The old page's dialog: Arkiv on (its save, on the worker's own model), no own choice stored.
        var model = Row(await ListAsync(), worker);
        model.ArchiveEnabled = true;
        Assert.That((await AdminService().UpdateDeviceUser(model)).Success, Is.True);
        Assert.That(Flags(await RowAsync(worker)), Is.EqualTo(new Dictionary<string, bool>
            { [Adhoc] = true, [Archive] = true, [Chemical] = true }), "arrange: " + Show(Flags(await RowAsync(worker))));
        Assert.That(await ChoicesAsync(worker), Is.EqualTo(new Dictionary<string, bool> { [Chemical] = true }));

        // The Redigér dialog's note, then the save.
        var note = (await RoleRights().RoleChangePreviewAsync(worker.SiteId, await RoleIdAsync("apprentice"))).Model;
        Assert.That(note.Changes, Is.Empty, "apprentice has the employee's standard: nothing moves");

        var saved = await RedigerAsync(worker, propertyId, "section-manager");

        var row = await RowAsync(worker);
        Assert.Multiple(() =>
        {
            Assert.That(Flags(row), Is.EqualTo(new Dictionary<string, bool>
                { [Adhoc] = true, [Archive] = true, [Chemical] = true }), Show(Flags(row)));
            Assert.That(saved.Warnings.Where(x => x.StartsWith(ComplianceRoleStandardsSync.AppliedKey)), Is.Empty,
                "nothing to write: Adhoc and Kemi are on, Arkiv was changed elsewhere and is kept");
        });
        Assert.That(await ChoicesAsync(worker), Is.EqualTo(new Dictionary<string, bool> { [Archive] = true }),
            "Arkiv changed elsewhere became an own choice; Kemi now equals the standard, so it follows it");

        // Back to Medarbejder: Kemi follows the new standard (off), Arkiv stays (own choice), Adhoc stays on.
        var preview = (await RoleRights().RoleChangePreviewAsync(worker.SiteId, await RoleIdAsync("employee"))).Model;
        Assert.That(preview.Changes.Select(x => (x.Fn, x.Value)), Is.EqualTo(new[] { (Chemical, false) }));

        var back = await RedigerAsync(worker, propertyId, "employee");

        Assert.That(back.Warnings, Does.Contain($"{ComplianceRoleStandardsSync.AppliedKey}:− Kemi"));
        Assert.That(Flags(await RowAsync(worker)), Is.EqualTo(new Dictionary<string, bool>
            { [Adhoc] = true, [Archive] = true, [Chemical] = false }));
        Assert.That(await ChoicesAsync(worker), Is.EqualTo(new Dictionary<string, bool> { [Archive] = true }));
    }

    [Test]
    public async Task RoleChange_ADemotionThatFailsBeforeTheCommit_LeavesNoExtraRight_AndTheNextSaveFinishesIt()
    {
        var (worker, propertyId) = await RoleWorkerAsync("section-manager");
        await SwitchOnAsync();
        Assert.That(Flags(await RowAsync(worker)), Is.EqualTo(new Dictionary<string, bool>
            { [Adhoc] = true, [Archive] = false, [Chemical] = true }));

        await FailingRedigerAsync(worker, propertyId, "employee");

        // The revoke landed before the commit; the role and the own choices rolled back.
        Assert.That(await RoleKeyAsync(worker), Is.EqualTo("section-manager"));
        Assert.That(Flags(await RowAsync(worker)), Is.EqualTo(new Dictionary<string, bool>
            { [Adhoc] = true, [Archive] = false, [Chemical] = false }), "fewer rights, never more");
        Assert.That(await ChoicesAsync(worker), Is.Empty);

        // The next save plans from the committed role and the own choices, and reaches the same result.
        var saved = await RedigerAsync(worker, propertyId, "employee");

        Assert.That(await RoleKeyAsync(worker), Is.EqualTo("employee"));
        Assert.That(saved.Warnings.Where(x => x.StartsWith(ComplianceRoleStandardsSync.AppliedKey)), Is.Empty,
            "Kemi is off already");
        Assert.That(Flags(await RowAsync(worker)), Is.EqualTo(new Dictionary<string, bool>
            { [Adhoc] = true, [Archive] = false, [Chemical] = false }));
        Assert.That(await ChoicesAsync(worker), Is.Empty, "every flag follows the employee standard");
    }

    [Test]
    public async Task RoleChange_APromotionThatFailsBeforeTheCommit_GivesNothing()
    {
        var (worker, propertyId) = await RoleWorkerAsync("employee");
        await SwitchOnAsync();

        await FailingRedigerAsync(worker, propertyId, "section-manager");

        Assert.That(await RoleKeyAsync(worker), Is.EqualTo("employee"));
        Assert.That(Flags(await RowAsync(worker)), Is.EqualTo(new Dictionary<string, bool>
            { [Adhoc] = true, [Archive] = false, [Chemical] = false }), "the grants come only after the commit");
        Assert.That(await ChoicesAsync(worker), Is.Empty);
    }

    [Test]
    public async Task Opsaetning_ApplyAfterAFailedDemotion_StoresNoExtraRight_AndTheRetryKeepsTheOwnChoice()
    {
        var (worker, propertyId) = await RoleWorkerAsync("section-manager");
        await SwitchOnAsync();
        await FailingRedigerAsync(worker, propertyId, "employee");

        // Godkend og overfør on the same worker while the role is still the old one.
        Assert.That((await ApplyAsync(worker, Adhoc, false)).Refused, Is.Empty);

        Assert.That(Flags(await RowAsync(worker)), Is.EqualTo(new Dictionary<string, bool>
            { [Adhoc] = false, [Archive] = false, [Chemical] = false }));
        Assert.That(await ChoicesAsync(worker), Is.EqualTo(new Dictionary<string, bool>
            { [Adhoc] = false, [Chemical] = false }), "measured against the committed section-manager standard");

        await RedigerAsync(worker, propertyId, "employee");

        Assert.That(Flags(await RowAsync(worker)), Is.EqualTo(new Dictionary<string, bool>
            { [Adhoc] = false, [Archive] = false, [Chemical] = false }), "no right comes back");
        Assert.That(await ChoicesAsync(worker), Is.EqualTo(new Dictionary<string, bool> { [Adhoc] = false }),
            "Adhoc off stays an own choice; Kemi off now equals the standard");
    }

    [Test]
    public async Task SwitchOn_APutWhileAlreadyOn_ChangesNothing_AndGivesNoTakenFunctionBack()
    {
        var (worker, propertyId) = await RoleWorkerAsync("section-manager");
        await SwitchOnAsync();
        // Opsætning takes Kemi away (an own choice); a failed demotion leaves the role as it was.
        Assert.That((await ApplyAsync(worker, Chemical, false)).Refused, Is.Empty);
        await FailingRedigerAsync(worker, propertyId, "employee");
        var flags = Flags(await RowAsync(worker));
        var choices = await ChoicesAsync(worker);

        var again = await SwitchOnAsync();

        Assert.That(again.Applied, Is.Empty);
        Assert.That(again.Refused, Is.Empty);
        Assert.That(Flags(await RowAsync(worker)), Is.EqualTo(flags));
        Assert.That(flags[Chemical], Is.False, "Kemi taken away stays away");
        Assert.That(await ChoicesAsync(worker), Is.EqualTo(choices));
    }

    [Test]
    public async Task Opret_WithTheSwitchOn_GivesTheNewWorkerTheRoleStandard()
    {
        await SwitchOnAsync();
        var propertyId = (await PropertyAsync()).Id;

        var created = await Saves().CreateAsync(new WorkerSaveModel
        {
            FirstName = "Jane", LastName = NewLastName(), PhoneNumber = Random.Shared.Next(20000000, 99999999).ToString(),
            Email = NewEmail(), LanguageCode = "da", HireDate = new DateOnly(2026, 12, 1), PropertyIds = [propertyId],
            TagIds = [], RoleId = await RoleIdAsync("employee")
        });

        Assert.That(created.Success, Is.True, created.Message);
        Assert.That(created.Model.Warnings, Does.Contain($"{ComplianceRoleStandardsSync.AppliedKey}:+ Adhoc"));
        var row = (await Functions().IndexAsync()).Model.Rows.Single(x => x.SiteId == created.Model.SiteId);
        Assert.That(row.Adhoc, Is.True);
        Assert.That(row.OwnChoice, Is.Empty);
    }

    // ------------------------------------------------------------------ Opsætning

    [Test]
    public async Task Opsaetning_AChangeAwayFromTheStandardIsAnOwnChoice_TickingBackDeletesIt()
    {
        var (worker, _) = await RoleWorkerAsync("employee");
        await SwitchOnAsync();

        Assert.That((await ApplyAsync(worker, Adhoc, false)).Refused, Is.Empty);
        Assert.That(await ChoicesAsync(worker), Is.EqualTo(new Dictionary<string, bool> { [Adhoc] = false }));
        Assert.That((await RowAsync(worker)).OwnChoice, Is.EqualTo(new[] { Adhoc }));

        Assert.That((await ApplyAsync(worker, Adhoc, true)).Refused, Is.Empty);
        Assert.That(await ChoicesAsync(worker), Is.Empty, "back to the standard: the own choice is deleted");
        Assert.That((await RowAsync(worker)).OwnChoice, Is.Empty);
        var stored = await Db.WorkerFunctionChoices.AsNoTracking().SingleAsync(x => x.SiteId == worker.SiteId);
        Assert.That(stored.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed), "removed, kept for its key");
    }

    /// <summary>The worker's row on Medarbejdere › Oversigt.</summary>
    private async Task<WorkerListRow> ListRowAsync(Worker w)
    {
        var index = await Saves().IndexAsync(new WorkerListRequest { Search = w.LastName });
        Assert.That(index.Success, Is.True, index.Message);
        return index.Model.Rows.Single(x => x.SiteId == w.SiteId);
    }

    [Test]
    public async Task Oversigt_SaysStandardOnlyWhileTheSwitchIsOnAndTheWorkerHasNoOwnChoice()
    {
        var (worker, _) = await RoleWorkerAsync("employee");
        Assert.That((await ListRowAsync(worker)).FollowsRoleStandard, Is.False, "switch off: no standard");

        await SwitchOnAsync();
        Assert.That((await ListRowAsync(worker)).FollowsRoleStandard, Is.True, "the role's standard, no own choice");

        Assert.That((await ApplyAsync(worker, Adhoc, false)).Refused, Is.Empty);
        Assert.That((await ListRowAsync(worker)).FollowsRoleStandard, Is.False, "an own choice");

        Assert.That((await ApplyAsync(worker, Adhoc, true)).Refused, Is.Empty);
        Assert.That((await ListRowAsync(worker)).FollowsRoleStandard, Is.True, "back to the standard");
    }

    [Test]
    public async Task Oversigt_GivesALoginItsGravatar_AndAWorkerWithoutALoginNone()
    {
        var (withLogin, _) = await RoleWorkerAsync("employee");
        var login = await LoginOfAsync(withLogin);
        var expected = login.ProfilePictureSnapshot != null
            ? $"api/images/login-page-images?fileName={login.ProfilePictureSnapshot}"
            : $"https://www.gravatar.com/avatar/{login.EmailSha256}?s=32&d=identicon";
        Assert.That((await ListRowAsync(withLogin)).AvatarUrl, Is.EqualTo(expected));

        var withoutLogin = await CreateWorkerAsync(web: false, email: "");
        Assert.That((await ListRowAsync(withoutLogin)).AvatarUrl, Is.Null);
    }

    // ------------------------------------------------------------------ switch off: today, exactly

    [Test]
    public async Task SwitchOff_NothingReadsOrWritesTheOwnChoices_AndARoleChangeMovesNoFlag()
    {
        var (worker, propertyId) = await RoleWorkerAsync("employee");
        var statements = new List<string>();
        var test = TestContext.CurrentContext.Test.FullName;
        using (var recorder = new Recorder(statements, test))
        using (DiagnosticListener.AllListeners.Subscribe(recorder))
        {
            Assert.That((await RowAsync(worker)).RoleStandard, Is.Null);
            Assert.That((await ApplyAsync(worker, Archive, true)).Refused, Is.Empty);
            var saved = await RedigerAsync(worker, propertyId, "owner");
            Assert.That(saved.Warnings.Where(x => x.StartsWith(ComplianceRoleStandardsSync.AppliedKey)), Is.Empty);
            Assert.That((await RoleRights().RoleChangePreviewAsync(worker.SiteId, await RoleIdAsync("employee"))).Model
                .Changes, Is.Empty);
        }

        Assert.That(statements.Where(x => x.Contains("WorkerFunctionChoice", StringComparison.Ordinal)), Is.Empty);
        Assert.That(Flags(await RowAsync(worker)), Is.EqualTo(new Dictionary<string, bool>
            { [Adhoc] = false, [Archive] = true, [Chemical] = false }), "the owner standard was not applied");
    }

    [Test]
    public async Task ModuleOff_TheSwitchCountsAsOff_AndAPutOnOnlyWritesTheSwitch()
    {
        var (worker, _) = await RoleWorkerAsync("owner");
        await Db.PluginConfigurationValues.Where(x => x.Name == ComplianceModuleSwitch.SettingName)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, "false"));

        var saved = await Standards().SaveRoleAsync(worker.SiteId, await RoleIdAsync("employee"),
            () => Task.FromResult(new WorkerProfile()), holdsLock: true);
        Assert.That(saved.Notes, Is.Empty, "a plain profile save");
        Assert.That((await Standards().RoleChangePreviewAsync(worker.SiteId, await RoleIdAsync("employee"))).Changes,
            Is.Empty);
        Assert.That(await Db.WorkerFunctionChoices.AnyAsync(x => x.SiteId == worker.SiteId), Is.False);
    }

    /// <summary>Records the EF commands this test sends (the guards' mechanism, scoped to one test).</summary>
    private sealed class Recorder(List<string> statements, string test) : IObserver<DiagnosticListener>,
        IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private const string CommandExecuting = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting";
        private readonly List<IDisposable> subscriptions = [];

        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore")
            {
                lock (subscriptions) subscriptions.Add(listener.Subscribe(this));
            }
        }

        public void OnNext(KeyValuePair<string, object?> evt)
        {
            if (evt.Key == CommandExecuting && evt.Value is CommandEventData data
                && TestContext.CurrentContext.Test.FullName == test)
            {
                lock (statements) statements.Add(data.Command.CommandText);
            }
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }

        public void Dispose()
        {
            lock (subscriptions) subscriptions.ForEach(x => x.Dispose());
        }
    }
}
