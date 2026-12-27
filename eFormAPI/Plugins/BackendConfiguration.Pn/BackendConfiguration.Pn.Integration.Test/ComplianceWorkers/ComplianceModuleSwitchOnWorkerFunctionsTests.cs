#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using BackendConfiguration.Pn.Infrastructure.Models;
using BackendConfiguration.Pn.Infrastructure.Models.AssignmentWorker;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAssignmentWorkerService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.CalendarAssignmentReconciliation;
using BackendConfiguration.Pn.Services.ChemicalInventoryService;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere › Opsætning" (R12): the matrix reads today's flags, and "Godkend og overfør"
/// writes Adhoc, Arkiv and Kemi through the shared saves; a locked cell is refused with its reason and the next cell
/// goes on. The name starts with a part 2 switch-on prefix (NewTableGuard) and the namespace is part 8's
/// (WorkerProfiles, PartEightTableGuard): neither guard is edited.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleSwitchOnWorkerFunctionsTests : LederWorkerTestBase
{
    private ComplianceWorkerFunctionsService Sut(IBackendConfigurationAssignmentWorkerService? workers = null)
    {
        var db = BackendConfigurationPnDbContext!;
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        var reconciliation = Substitute.For<ICalendarAssignmentReconciliationService>();
        var saves = new ComplianceWorkersService(AdminService(), db, LederTestData.CoreHelper(Core),
            ServiceCaller(ActorId, isAdmin: true), localization);
        var coverage = new ComplianceWorkerCoverageService(saves, AdminService(), db, LederTestData.CoreHelper(Core),
            new WorkerTagMembershipService(LederTestData.CoreHelper(Core), db), reconciliation, localization,
            TestContextLogger<ComplianceWorkerCoverageService>.Instance);
        var chemicals = new ChemicalInventoryService(db, new ChemicalPermissionService(db),
            Substitute.For<IChemicalRegisterReader>(), Substitute.For<IChemicalNameDirectory>(),
            Substitute.For<IAdhocPhotoStorage>(), Substitute.For<IChemicalBaseClient>(), TimeProvider.System,
            new SharedAreaWriter(db, new TailBitePropertyLock(db)));
        return new ComplianceWorkerFunctionsService(workers ?? AdminService(), coverage, chemicals, db,
            ServiceCaller(ActorId, isAdmin: true), localization, LederTestData.CoreHelper(Core), TimePlanningPnDbContext!);
    }

    private async Task<WorkerFunctionsRow> RowAsync(Worker w)
    {
        var index = await Sut().IndexAsync();
        Assert.That(index.Success, Is.True, index.Message);
        return index.Model.Rows.Single(x => x.SiteId == w.SiteId);
    }

    private async Task<WorkerFunctionsApplyResult> ApplyAsync(params WorkerFunctionChange[] changes)
    {
        var result = await Sut().ApplyAsync(new WorkerFunctionsApplyModel { Changes = [.. changes] });
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private static WorkerFunctionChange Change(Worker w, string fn, bool value) => new() { SiteId = w.SiteId, Fn = fn, Value = value };

    private async Task<Worker> WorkerOnPropertyAsync(bool archive = false)
    {
        var worker = await CreateWorkerAsync(archive: archive);
        await LinkAsync((await PropertyAsync()).Id, worker.SiteId);
        return worker;
    }

    private Task<List<ChemicalWorkerPermission>> PermissionsAsync(Worker w) =>
        BackendConfigurationPnDbContext!.ChemicalWorkerPermissions.AsNoTracking()
            .Where(x => x.WorkerId == w.SiteId && x.WorkflowState != Constants.WorkflowStates.Removed).ToListAsync();

    [Test]
    public async Task Index_ShowsTodaysFlags_AndLocksWhatTheSharedSavesWouldRefuse()
    {
        var onProperty = await WorkerOnPropertyAsync(archive: true);
        var withoutProperty = await CreateWorkerAsync(email: $"{Guid.NewGuid():N}_invalid@example.com");

        var a = await RowAsync(onProperty);
        var b = await RowAsync(withoutProperty);

        Assert.Multiple(() =>
        {
            Assert.That(a.Compliance, Is.True, "a worker with a live property");
            Assert.That(a.Archive, Is.True);
            Assert.That(a.Adhoc, Is.False);
            Assert.That(a.Chemical, Is.False);
            Assert.That(new[] { a.Locks.Adhoc, a.Locks.Archive, a.Locks.Chemical }, Is.All.Null);

            Assert.That(b.Compliance, Is.False);
            Assert.That(b.Locks.Adhoc, Is.EqualTo(ComplianceWorkerErrors.FunctionsNoProperty));
            Assert.That(b.Locks.Chemical, Is.EqualTo(ComplianceWorkerErrors.FunctionsNoProperty));
            Assert.That(b.Locks.Archive, Is.EqualTo(ComplianceWorkerErrors.FunctionsArchiveNeedsLogin));
        });
    }

    [Test]
    public async Task Archive_IsWrittenThroughUpdateDeviceUser_AndReadBack()
    {
        var worker = await WorkerOnPropertyAsync();

        var on = await ApplyAsync(Change(worker, WorkerFunctionNames.Archive, true));
        Assert.That(on.Refused, Is.Empty, string.Join(",", on.Refused.Select(x => x.Reason)));
        Assert.That(on.Applied, Is.EqualTo(1));
        Assert.That((await RowAsync(worker)).Archive, Is.True);

        var off = await ApplyAsync(Change(worker, WorkerFunctionNames.Archive, false));
        Assert.That(off.Applied, Is.EqualTo(1), string.Join(",", off.Refused.Select(x => x.Reason)));
        Assert.That((await RowAsync(worker)).Archive, Is.False);
    }

    [Test]
    public async Task Adhoc_IsWrittenThroughTheAssignmentUpdate_OnEveryPropertyRow_AndKeepsTheProperties()
    {
        var worker = await WorkerOnPropertyAsync();
        var second = await PropertyAsync();
        await LinkAsync(second.Id, worker.SiteId);

        var result = await ApplyAsync(Change(worker, WorkerFunctionNames.Adhoc, true));

        Assert.That(result.Refused, Is.Empty, string.Join(",", result.Refused.Select(x => x.Reason + ":" + x.Message)));
        var rows = await BackendConfigurationPnDbContext!.PropertyWorkers.AsNoTracking()
            .Where(x => x.WorkerId == worker.SiteId && x.WorkflowState != Constants.WorkflowStates.Removed).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(2), "no property is taken away");
            Assert.That(rows.Select(x => x.TaskManagementEnabled), Is.All.True);
        });
        Assert.That((await RowAsync(worker)).Adhoc, Is.True);
    }

    [Test]
    public async Task Chemical_TickGivesViewAndRegister_UntickTakesThem_AndATickKeepsTheOtherFlags()
    {
        var worker = await WorkerOnPropertyAsync();

        var on = await ApplyAsync(Change(worker, WorkerFunctionNames.Chemical, true));
        Assert.That(on.Refused, Is.Empty, string.Join(",", on.Refused.Select(x => x.Reason + ":" + x.Message)));
        var given = (await PermissionsAsync(worker)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(given.View, Is.True);
            Assert.That(given.Register, Is.True);
            Assert.That(given.Admin, Is.False);
        });
        Assert.That((await RowAsync(worker)).Chemical, Is.True);

        var off = await ApplyAsync(Change(worker, WorkerFunctionNames.Chemical, false));
        Assert.That(off.Applied, Is.EqualTo(1), string.Join(",", off.Refused.Select(x => x.Reason + ":" + x.Message)));
        var taken = (await PermissionsAsync(worker)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(taken.View, Is.False);
            Assert.That(taken.Register, Is.False);
        });

        // Option B: a tick writes only View and Register. (An untick with another flag set is locked, see below.)
        await BackendConfigurationPnDbContext!.ChemicalWorkerPermissions.Where(x => x.Id == given.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.Stock, true));
        var again = await ApplyAsync(Change(worker, WorkerFunctionNames.Chemical, true));
        Assert.That(again.Applied, Is.EqualTo(1), string.Join(",", again.Refused.Select(x => x.Reason + ":" + x.Message)));
        var kept = (await PermissionsAsync(worker)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(kept.View, Is.True);
            Assert.That(kept.Register, Is.True);
            Assert.That(kept.Stock, Is.True, "option B: only View and Register");
        });
    }

    [Test]
    public async Task ALockedCell_IsRefusedWithItsReason_AndTheNextCellGoesOn()
    {
        var withoutProperty = await CreateWorkerAsync();
        var onProperty = await WorkerOnPropertyAsync();

        var result = await ApplyAsync(
            Change(withoutProperty, WorkerFunctionNames.Adhoc, true),
            Change(withoutProperty, WorkerFunctionNames.Chemical, true),
            Change(onProperty, WorkerFunctionNames.Archive, true),
            Change(onProperty, WorkerFunctionNames.Adhoc, false));

        Assert.Multiple(() =>
        {
            Assert.That(result.Refused.Select(x => (x.SiteId, x.Fn, x.Reason)), Is.EquivalentTo(new[]
            {
                (withoutProperty.SiteId, WorkerFunctionNames.Adhoc, ComplianceWorkerErrors.FunctionsNoProperty),
                (withoutProperty.SiteId, WorkerFunctionNames.Chemical, ComplianceWorkerErrors.FunctionsNoProperty)
            }));
            Assert.That(result.Applied, Is.EqualTo(2), "Arkiv written; Adhoc off already off counts as applied");
        });
        Assert.That((await RowAsync(onProperty)).Archive, Is.True);
    }

    [Test]
    public async Task AKemiAdmin_CannotBeUnticked_AndAnUnknownWorkerIsNotFound()
    {
        var worker = await WorkerOnPropertyAsync();
        var propertyId = (await BackendConfigurationPnDbContext!.PropertyWorkers.AsNoTracking()
            .FirstAsync(x => x.WorkerId == worker.SiteId)).PropertyId;
        await new ChemicalWorkerPermission
        {
            PropertyId = propertyId, WorkerId = worker.SiteId, View = true, Admin = true,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(BackendConfigurationPnDbContext);

        Assert.That((await RowAsync(worker)).Locks.Chemical, Is.EqualTo(ComplianceWorkerErrors.FunctionsChemicalAdmin));
        var result = await ApplyAsync(Change(worker, WorkerFunctionNames.Chemical, false),
            new WorkerFunctionChange { SiteId = int.MaxValue, Fn = WorkerFunctionNames.Adhoc, Value = true });

        Assert.Multiple(() =>
        {
            Assert.That(result.Refused.Select(x => x.Reason), Is.EquivalentTo(new[]
                { ComplianceWorkerErrors.FunctionsChemicalAdmin, ComplianceWorkerErrors.NotFound }));
            Assert.That(result.Applied, Is.Zero);
        });
        Assert.That((await PermissionsAsync(worker)).Single().View, Is.True, "nothing written");
    }

    [Test]
    public async Task AnInvalidRequest_IsRefusedWhole()
    {
        var worker = await CreateWorkerAsync();
        var e = await Assert.ThrowsAsync<ComplianceRequestException>(async () => await Sut().ApplyAsync(
            new WorkerFunctionsApplyModel { Changes = [Change(worker, "timeRegistration", true)] }));
        Assert.That(e!.ErrorKeys, Is.EqualTo(new[] { ComplianceWorkerErrors.FunctionsNotWritable }));
    }

    [Test]
    public async Task AKemiUntick_IsRefused_WhileRemoveStockOrManageLocationsIsSet()
    {
        var worker = await WorkerOnPropertyAsync();
        var on = await ApplyAsync(Change(worker, WorkerFunctionNames.Chemical, true));
        Assert.That(on.Refused, Is.Empty, string.Join(",", on.Refused.Select(x => x.Reason + ":" + x.Message)));
        await BackendConfigurationPnDbContext!.ChemicalWorkerPermissions.Where(x => x.WorkerId == worker.SiteId)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.ManageLocations, true));

        Assert.That((await RowAsync(worker)).Locks.Chemical, Is.EqualTo(ComplianceWorkerErrors.FunctionsChemicalRights));
        var off = await ApplyAsync(Change(worker, WorkerFunctionNames.Chemical, false));

        Assert.That(off.Refused.Select(x => x.Reason), Is.EqualTo(new[] { ComplianceWorkerErrors.FunctionsChemicalRights }));
        Assert.That((await PermissionsAsync(worker)).Single().View, Is.True, "nothing written");
    }

    /// <summary>
    /// The real assignment service behind a forwarder that can run a step (a save on the old page) before or after
    /// UpdateDeviceUser, or after Update.
    /// </summary>
    private IBackendConfigurationAssignmentWorkerService Forwarder(Func<DeviceUserModel, Task>? beforeUpdateDeviceUser = null,
        Func<PropertyAssignWorkersModel, Task>? afterUpdate = null, Func<DeviceUserModel, Task>? afterUpdateDeviceUser = null)
    {
        var real = AdminService();
        var workers = Substitute.For<IBackendConfigurationAssignmentWorkerService>();
        workers.IndexDeviceUser(Arg.Any<PropertyWorkersFiltrationModel>())
            .Returns(ci => real.IndexDeviceUser(ci.Arg<PropertyWorkersFiltrationModel>()));
        workers.Update(Arg.Any<PropertyAssignWorkersModel>()).Returns(async ci =>
        {
            var model = ci.Arg<PropertyAssignWorkersModel>();
            var updated = await real.Update(model);
            if (afterUpdate != null)
            {
                await afterUpdate(model);
            }

            return updated;
        });
        workers.UpdateDeviceUser(Arg.Any<DeviceUserModel>()).Returns(async ci =>
        {
            var model = ci.Arg<DeviceUserModel>();
            if (beforeUpdateDeviceUser != null)
            {
                await beforeUpdateDeviceUser(model);
            }

            var updated = await real.UpdateDeviceUser(model);
            if (afterUpdateDeviceUser != null)
            {
                await afterUpdateDeviceUser(model);
            }

            return updated;
        });
        return workers;
    }

    private static Task<AssignedSite> LiveAssignedSiteAsync(IQueryable<AssignedSite> sites, Worker w) =>
        sites.SingleAsync(x => x.SiteId == w.SiteUid && x.WorkflowState != Constants.WorkflowStates.Removed);

    private async Task ResignAsync(Worker worker)
    {
        var resigned = await UpdateAsync(worker, Admin, resigned: true);
        Assert.That(resigned.Success, Is.True, resigned.Message);
    }

    /// <summary>
    /// The security finding: the apply must not send back a worker model read before another save. B is resigned on
    /// the old page while A's Arkiv is written; B is then read again, is no longer active, and is not written.
    /// </summary>
    [Test]
    public async Task AWorkerResignedDuringTheApply_IsNotFound_AndStaysResigned()
    {
        var a = await WorkerOnPropertyAsync();
        var b = await WorkerOnPropertyAsync();
        Assert.That(a.SiteId, Is.LessThan(b.SiteId), "the apply goes in site id order");
        var workers = Forwarder(beforeUpdateDeviceUser: async model =>
        {
            if (model.SiteId == a.SiteId)
            {
                await ResignAsync(b);
            }
        });

        var result = await Sut(workers).ApplyAsync(new WorkerFunctionsApplyModel
        {
            Changes = [Change(a, WorkerFunctionNames.Archive, true), Change(b, WorkerFunctionNames.Archive, true)]
        });

        Assert.That(result.Success, Is.True, result.Message);
        Assert.Multiple(async () =>
        {
            Assert.That(result.Model.Refused.Select(x => (x.SiteId, x.Reason)),
                Is.EqualTo(new[] { (b.SiteId, ComplianceWorkerErrors.NotFound) }));
            Assert.That(result.Model.Applied, Is.EqualTo(1));
            Assert.That((await ListAsync()).Any(x => x.SiteId == b.SiteId), Is.False, "B stays resigned");
        });
    }

    /// <summary>
    /// The second finding: within one worker the Adhoc write (the assignment Update) runs before the Arkiv save. A
    /// resign on the old page between the two must not be undone: the Arkiv save reads the worker again and refuses.
    /// </summary>
    [Test]
    public async Task AResignBetweenTheAdhocAndTheArkivWrite_IsNotUndone()
    {
        var worker = await WorkerOnPropertyAsync();
        var workers = Forwarder(afterUpdate: async model =>
        {
            if (model.SiteId == worker.SiteId)
            {
                await ResignAsync(worker);
            }
        });

        var result = await Sut(workers).ApplyAsync(new WorkerFunctionsApplyModel
        {
            Changes = [Change(worker, WorkerFunctionNames.Adhoc, true), Change(worker, WorkerFunctionNames.Archive, true)]
        });

        Assert.That(result.Success, Is.True, result.Message);
        _ = workers.DidNotReceive().UpdateDeviceUser(Arg.Any<DeviceUserModel>());
        Assert.Multiple(async () =>
        {
            Assert.That(result.Model.Refused.Select(x => (x.Fn, x.Reason)), Is.EquivalentTo(new[]
            {
                (WorkerFunctionNames.Archive, ComplianceWorkerErrors.NotFound),
                // Written, but the read-back no longer finds an active worker.
                (WorkerFunctionNames.Adhoc, ComplianceWorkerErrors.FunctionsNotApplied)
            }));
            Assert.That((await ListAsync()).Any(x => x.SiteId == worker.SiteId), Is.False, "the worker stays resigned");
        });
    }

    /// <summary>
    /// The same in the other order: the Arkiv save runs first, the worker is resigned on the old page after it, and the
    /// Adhoc write must not run the assignment Update (it would deploy the Adhoc eForms to a resigned worker).
    /// </summary>
    [Test]
    public async Task AResignBetweenTheArkivAndTheAdhocWrite_RunsNoAdhocUpdate()
    {
        var worker = await WorkerOnPropertyAsync();
        var workers = Forwarder(afterUpdateDeviceUser: async model =>
        {
            if (model.SiteId == worker.SiteId)
            {
                await ResignAsync(worker);
            }
        });

        var result = await Sut(workers).ApplyAsync(new WorkerFunctionsApplyModel
        {
            Changes = [Change(worker, WorkerFunctionNames.Archive, true), Change(worker, WorkerFunctionNames.Adhoc, true)]
        });

        Assert.That(result.Success, Is.True, result.Message);
        _ = workers.DidNotReceive().Update(Arg.Any<PropertyAssignWorkersModel>());
        Assert.Multiple(async () =>
        {
            Assert.That(result.Model.Refused.Select(x => (x.Fn, x.Reason)), Is.EquivalentTo(new[]
            {
                (WorkerFunctionNames.Adhoc, ComplianceWorkerErrors.NotFound),
                // Written, but the read-back no longer finds an active worker.
                (WorkerFunctionNames.Archive, ComplianceWorkerErrors.FunctionsNotApplied)
            }));
            Assert.That((await ListAsync()).Any(x => x.SiteId == worker.SiteId), Is.False, "the worker stays resigned");
        });
    }

    /// <summary>
    /// Another request turns mobile access on between the Adhoc and the Arkiv write. The read before the Arkiv save
    /// must see that change, not the row this request's time-planning context already tracks, or the save undoes it.
    /// </summary>
    [Test]
    public async Task AMobileAccessChangeFromAnotherRequestDuringTheApply_IsNotUndone()
    {
        var worker = await CreateWorkerAsync(timeRegistration: true);
        await LinkAsync((await PropertyAsync()).Id, worker.SiteId);
        bool? saved = null;
        var workers = Forwarder(beforeUpdateDeviceUser: model =>
        {
            saved = model.EnableMobileAccess;
            return Task.CompletedTask;
        }, afterUpdate: async model =>
        {
            if (model.SiteId == worker.SiteId)
            {
                await using var other = CreateFreshTimePlanningDbContext();
                var assigned = await LiveAssignedSiteAsync(other.AssignedSites, worker);
                assigned.EnableMobileAccess = true;
                await other.SaveChangesAsync();
            }
        });

        var result = await Sut(workers).ApplyAsync(new WorkerFunctionsApplyModel
        {
            Changes = [Change(worker, WorkerFunctionNames.Adhoc, true), Change(worker, WorkerFunctionNames.Archive, true)]
        });

        Assert.That(result.Success, Is.True, result.Message);
        _ = workers.Received(1).UpdateDeviceUser(Arg.Any<DeviceUserModel>());
        await using var check = CreateFreshTimePlanningDbContext();
        var after = await LiveAssignedSiteAsync(check.AssignedSites.AsNoTracking(), worker);
        Assert.Multiple(() =>
        {
            Assert.That(result.Model.Refused, Is.Empty);
            Assert.That(result.Model.Applied, Is.EqualTo(2));
            // The model the Arkiv save writes: a tracked, stale row would hand it the old value (EF would then skip the
            // unchanged column, so the stored value alone does not show it).
            Assert.That(saved, Is.True, "the Arkiv save carries the other request's value");
            Assert.That(after.EnableMobileAccess, Is.True, "the other request's change stays");
        });
    }
}
