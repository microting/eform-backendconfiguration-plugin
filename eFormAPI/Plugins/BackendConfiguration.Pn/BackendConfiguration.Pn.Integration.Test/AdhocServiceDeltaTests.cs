#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Delta <c>ListTasks</c> (spec §10.1, WS-G Task 2): changed tasks with a 5 s overlap, tombstones, the authoritative
/// visible id set, and a full resync for an old or unparsable cursor.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceDeltaTests : TestBaseSetup
{
    // SDK site ids no seeded PropertyWorker row uses.
    private const int Creator = 72001;
    private const int Recipient = 72003;
    private const int GroupTagId = 72900;

    private static AdhocTaskCreateModel Draft(int propertyId, List<int>? assigned = null) => new()
    {
        Title = "Fix the leak",
        Description = "Kitchen sink",
        PropertyId = propertyId,
        AssignedWorkerIds = assigned ?? [],
        PhotoIds = [],
    };

    private Task<int> PropertyWithAsync(params int[] siteIds) =>
        AdhocTestKit.PropertyWithAsync(BackendConfigurationPnDbContext!, siteIds);

    private Task SetUpdatedAtAsync(int taskId, DateTime updatedAt) =>
        AdhocTestKit.SetUpdatedAtAsync(BackendConfigurationPnDbContext!, taskId, updatedAt);

    /// <summary>
    /// The delta read on its own context, as a separate request has: the test context still tracks the rows it
    /// created, with the UpdatedAt from before the test rewound it.
    /// </summary>
    private BackendConfigurationAdhocService FreshSut() => AdhocTestKit.CreateSut(CreateFreshContext());

    private Microting.EformBackendConfigurationBase.Infrastructure.Data.BackendConfigurationPnDbContext CreateFreshContext()
    {
        var db = CreateFreshBackendConfigurationDbContext();
        _freshContexts.Add(db);
        return db;
    }

    private readonly List<Microting.EformBackendConfigurationBase.Infrastructure.Data.BackendConfigurationPnDbContext>
        _freshContexts = [];

    [TearDown]
    public async Task DisposeFreshContexts()
    {
        foreach (var db in _freshContexts)
        {
            await db.DisposeAsync();
        }

        _freshContexts.Clear();
    }

    /// <summary>
    /// Membership of <see cref="Recipient"/> in <see cref="GroupTagId"/> on <paramref name="propertyId"/>, switchable
    /// through <paramref name="member"/>: both the list query's (property, tag) lookup and the facts' member lookup.
    /// </summary>
    private static IWorkerTagMembershipService GroupTags(StrongBox<bool> member, int propertyId)
    {
        var tags = Substitute.For<IWorkerTagMembershipService>();
        tags.GetTagIdsForSitesByPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(ci => member.Value && ci.Arg<IReadOnlyCollection<int>>().Contains(Recipient)
                ? new Dictionary<int, HashSet<int>> { [propertyId] = [GroupTagId] }
                : new Dictionary<int, HashSet<int>>());
        tags.GetLiveMemberSiteIdsOnPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<int>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => member.Value ? [Recipient] : new HashSet<int>());
        return tags;
    }

    private static string Cursor(DateTime utc) => utc.Ticks.ToString(CultureInfo.InvariantCulture);

    private static IEFormCoreService CoreHelperFor(eFormCore.Core core) => AdhocTestKit.CoreHelperFor(core);

    [Test]
    public async Task Delta_ReturnsOnlyTasksChangedSinceTheCursor_WithA5SecondOverlap()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);
        var a = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId));
        var b = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId));
        var cursor = DateTime.UtcNow;
        await SetUpdatedAtAsync(a.Id, cursor.AddSeconds(-10));
        await SetUpdatedAtAsync(b.Id, cursor.AddSeconds(-3));

        var delta = await FreshSut()
            .ListTasksDelta(AdhocTestKit.Worker(Creator), TaskScopeFilter.All, propertyId, Cursor(cursor));

        Assert.That(delta.FullResync, Is.False);
        Assert.That(delta.Tasks.Select(t => t.Id), Is.EqualTo(new[] { b.Id }));
        Assert.That(delta.VisibleTaskIds, Is.EquivalentTo(new[] { a.Id, b.Id }));
        Assert.That(delta.RemovedTaskIds, Is.Empty);
    }

    [Test]
    public async Task Delta_ChildMutations_BringTheTaskBack()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, CoreHelperFor(await GetCore()));
        var commented = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId));
        var photographed = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId));
        var untouched = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId));
        var past = DateTime.UtcNow.AddHours(-1);
        foreach (var id in new[] { commented.Id, photographed.Id, untouched.Id })
        {
            await SetUpdatedAtAsync(id, past);
        }

        var cursor = Cursor(DateTime.UtcNow);
        await sut.AddComment(AdhocTestKit.Worker(Creator), commented.Id, "hi");
        await sut.SavePhoto(AdhocTestKit.Worker(Creator), photographed.Id, Encoding.UTF8.GetBytes("x"), "image/png");

        var delta = await FreshSut().ListTasksDelta(AdhocTestKit.Worker(Creator), TaskScopeFilter.All, propertyId, cursor);

        Assert.That(delta.Tasks.Select(t => t.Id), Is.EquivalentTo(new[] { commented.Id, photographed.Id }));
    }

    [Test]
    public async Task Delta_DeletedTask_IsATombstone_AndNotVisible()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);
        var kept = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId));
        var deleted = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId));
        var cursor = Cursor(DateTime.UtcNow);
        await sut.Delete(AdhocTestKit.Worker(Creator), deleted.Id);

        var delta = await sut.ListTasksDelta(AdhocTestKit.Worker(Creator), TaskScopeFilter.All, null, cursor);

        Assert.That(delta.RemovedTaskIds, Does.Contain(deleted.Id));
        Assert.That(delta.VisibleTaskIds, Does.Contain(kept.Id));
        Assert.That(delta.VisibleTaskIds, Does.Not.Contain(deleted.Id));
        Assert.That(delta.Tasks.Select(t => t.Id), Does.Not.Contain(deleted.Id));
    }

    public enum AccessLoss
    {
        PropertyWorkerRemoved,
        AssignmentRemoved,
        GroupMembershipLost,
    }

    [TestCase(AccessLoss.PropertyWorkerRemoved)]
    [TestCase(AccessLoss.AssignmentRemoved)]
    [TestCase(AccessLoss.GroupMembershipLost)]
    public async Task Delta_VisibleIds_DropATaskWhenAccessIsLost(AccessLoss loss)
    {
        var db = BackendConfigurationPnDbContext!;
        var propertyId = await PropertyWithAsync(Creator, Recipient);
        var member = new StrongBox<bool>(true);
        var tags = GroupTags(member, propertyId);

        var viaGroup = loss == AccessLoss.GroupMembershipLost;
        var task = await AdhocTestKit.CreateSut(db, tags: tags)
            .CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, viaGroup ? [] : [Recipient]));
        if (viaGroup)
        {
            await new AdhocTaskGroupAssignment { AdhocTaskId = task.Id, WorkerTagId = GroupTagId }.Create(db);
        }

        var first = await AdhocTestKit.CreateSut(db, tags: tags)
            .ListTasksDelta(AdhocTestKit.Worker(Recipient), TaskScopeFilter.All, null, "");
        Assert.That(first.VisibleTaskIds, Does.Contain(task.Id), "visible before the loss");
        var rowBefore = await db.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == task.Id);

        switch (loss)
        {
            case AccessLoss.PropertyWorkerRemoved:
                var propertyWorker = await db.PropertyWorkers.SingleAsync(pw =>
                    pw.PropertyId == propertyId && pw.WorkerId == Recipient);
                await propertyWorker.Delete(db);
                break;
            case AccessLoss.AssignmentRemoved:
                var assignment = await db.AdhocTaskAssignments.SingleAsync(a =>
                    a.AdhocTaskId == task.Id && a.WorkerId == Recipient);
                await assignment.Delete(db);
                break;
            case AccessLoss.GroupMembershipLost:
                member.Value = false;
                break;
        }

        var rowAfter = await db.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == task.Id);
        Assert.That(rowAfter.UpdatedAt, Is.EqualTo(rowBefore.UpdatedAt), "the task row itself did not change");

        var next = await AdhocTestKit.CreateSut(db, tags: tags)
            .ListTasksDelta(AdhocTestKit.Worker(Recipient), TaskScopeFilter.All, null, first.NextCursor);

        Assert.That(next.FullResync, Is.False);
        Assert.That(next.VisibleTaskIds, Does.Not.Contain(task.Id));
        Assert.That(next.Tasks.Select(t => t.Id), Does.Not.Contain(task.Id));
    }

    public enum AccessGain
    {
        PropertyGranted,
        GroupMembershipGained,
    }

    /// <summary>
    /// Visibility gained without a change to the task row: the id is in VisibleTaskIds but not in Tasks, and the
    /// client fetches it with GetTask (the contract on IBackendConfigurationAdhocService.ListTasksDelta).
    /// </summary>
    [TestCase(AccessGain.PropertyGranted)]
    [TestCase(AccessGain.GroupMembershipGained)]
    public async Task Delta_VisibleIds_GainATaskWithoutARowChange_ThatIsNotInTasks(AccessGain gain)
    {
        var db = BackendConfigurationPnDbContext!;
        var viaGroup = gain == AccessGain.GroupMembershipGained;
        var propertyId = viaGroup ? await PropertyWithAsync(Creator, Recipient) : await PropertyWithAsync(Creator);
        var member = new StrongBox<bool>(false);
        var tags = GroupTags(member, propertyId);

        var task = await AdhocTestKit.CreateSut(db, tags: tags)
            .CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, viaGroup ? [] : [Recipient]));
        if (viaGroup)
        {
            await new AdhocTaskGroupAssignment { AdhocTaskId = task.Id, WorkerTagId = GroupTagId }.Create(db);
        }

        await SetUpdatedAtAsync(task.Id, DateTime.UtcNow.AddHours(-1));
        var first = await AdhocTestKit.CreateSut(CreateFreshContext(), tags: tags)
            .ListTasksDelta(AdhocTestKit.Worker(Recipient), TaskScopeFilter.All, null, "");
        Assert.That(first.VisibleTaskIds, Does.Not.Contain(task.Id), "not visible before the gain");

        if (viaGroup)
        {
            member.Value = true;
        }
        else
        {
            await AdhocTestKit.GrantPropertyAccessAsync(db, propertyId, Recipient);
        }

        var next = await AdhocTestKit.CreateSut(CreateFreshContext(), tags: tags)
            .ListTasksDelta(AdhocTestKit.Worker(Recipient), TaskScopeFilter.All, null, first.NextCursor);

        Assert.That(next.FullResync, Is.False);
        Assert.That(next.VisibleTaskIds, Does.Contain(task.Id));
        Assert.That(next.Tasks.Select(t => t.Id), Does.Not.Contain(task.Id), "the row did not change since the cursor");
    }

    [TestCase("abc")]
    [TestCase("-5")]
    [TestCase("old")]
    [TestCase("future")]
    public async Task Delta_OldOrBadCursor_IsAFullResync(string cursor)
    {
        cursor = cursor switch
        {
            "old" => Cursor(DateTime.UtcNow.AddDays(-31)),
            "future" => Cursor(DateTime.UtcNow.AddMinutes(1)),
            _ => cursor,
        };

        var propertyId = await PropertyWithAsync(Creator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);
        var a = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId));
        var b = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId));
        await SetUpdatedAtAsync(a.Id, DateTime.UtcNow.AddDays(-60));
        var deleted = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId));
        await sut.Delete(AdhocTestKit.Worker(Creator), deleted.Id);

        var delta = await sut.ListTasksDelta(AdhocTestKit.Worker(Creator), TaskScopeFilter.All, propertyId, cursor);

        Assert.That(delta.FullResync, Is.True);
        Assert.That(delta.Tasks.Select(t => t.Id), Is.EquivalentTo(new[] { a.Id, b.Id }));
        Assert.That(delta.VisibleTaskIds, Is.EquivalentTo(new[] { a.Id, b.Id }));
        Assert.That(delta.RemovedTaskIds, Is.Empty);
        Assert.That(delta.NextCursor, Is.Not.Empty);
    }

    [Test]
    public async Task Delta_NextCursor_IsUtcTicksTakenBeforeTheRead()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);
        await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId));

        var before = DateTime.UtcNow.Ticks;
        var delta = await sut.ListTasksDelta(AdhocTestKit.Worker(Creator), TaskScopeFilter.All, propertyId,
            Cursor(DateTime.UtcNow.AddMinutes(-1)));
        var after = DateTime.UtcNow.Ticks;

        var next = long.Parse(delta.NextCursor, NumberStyles.None, CultureInfo.InvariantCulture);
        Assert.That(next, Is.InRange(before, after));
        // The full and the delta list agree on what is visible.
        var full = await sut.ListTasks(AdhocTestKit.Worker(Creator), TaskScopeFilter.All, propertyId);
        Assert.That(delta.VisibleTaskIds, Is.EqualTo(full.Select(t => t.Id)));
    }
}
