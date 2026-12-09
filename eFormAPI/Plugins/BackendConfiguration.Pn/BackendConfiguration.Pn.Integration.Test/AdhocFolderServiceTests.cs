#nullable enable
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Adhoc folders (spec §12, p1-s4-01) over the real database: tree read with open counts, create, rename, the W11 move
/// rules, delete of a subtree (tasks to "Uden mappe") and the bulk task move.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocFolderServiceTests : TestBaseSetup
{
    private static int NewSite() => AdhocTestKit.NextSiteId();

    [SetUp]
    public async Task CleanAdhocTables()
    {
        await AdhocTestKit.CleanAdhocAsync(BackendConfigurationPnDbContext!);
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, false);
    }

    private AdhocFolderService Sut() =>
        new(BackendConfigurationPnDbContext!, new AdhocAccessResolver(BackendConfigurationPnDbContext!));

    private static readonly AdhocActor Owner = AdhocTestKit.Owner();

    private async Task<AdhocFolder> FolderAsync(string name, int? parentId = null, int sortOrder = 1024)
    {
        var folder = new AdhocFolder { Name = name, ParentId = parentId, SortOrder = sortOrder };
        await folder.Create(BackendConfigurationPnDbContext!);
        return folder;
    }

    private async Task<AdhocTaskEntity> TaskAsync(int propertyId, int? folderId,
        AdhocTaskStatus status = AdhocTaskStatus.New, bool removed = false)
    {
        var task = new AdhocTaskEntity
        {
            Title = "Fix the leak",
            Description = "",
            PropertyId = propertyId,
            FolderId = folderId,
            Status = status,
            EditVersion = 5,
        };
        await task.Create(BackendConfigurationPnDbContext!);
        if (removed)
        {
            await task.Delete(BackendConfigurationPnDbContext!);
        }

        return task;
    }

    private async Task<int> PropertyAsync() =>
        (await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!)).Id;

    /// <summary>Enforcement on, and a web user who is leader on <paramref name="propertyId"/> only.</summary>
    private async Task<AdhocActor> LeaderOnAsync(int propertyId)
    {
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, true);
        var site = NewSite();
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, propertyId, site);
        await AdhocTestKit.MakeLeaderAsync(BackendConfigurationPnDbContext!, site);
        return AdhocTestKit.WebUser(site, false, site);
    }

    /// <summary>Enforcement on, and a web user with no site, no claim and no admin flag: no Adhoc role at all.</summary>
    private async Task<AdhocActor> NoRoleAsync()
    {
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, true);
        return AdhocTestKit.WebUser(NewSite());
    }

    /// <summary>Enforcement on, and a web user who works on <paramref name="propertyId"/> without being leader.</summary>
    private async Task<AdhocActor> EmployeeOnAsync(int propertyId)
    {
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, true);
        var site = NewSite();
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, propertyId, site);
        return AdhocTestKit.WebUser(site, false, site);
    }

    private Task<AdhocFolder> ReadFolderAsync(int id) =>
        BackendConfigurationPnDbContext!.AdhocFolders.AsNoTracking().SingleAsync(f => f.Id == id);

    private Task<AdhocTaskEntity> ReadTaskAsync(int id) =>
        BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == id);

    private Task<List<AdhocTaskEvent>> MovedEventsAsync(int taskId) =>
        BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .Where(e => e.AdhocTaskId == taskId && e.Type == AdhocEventType.MovedToFolder).ToListAsync();

    private static JsonElement Payload(AdhocTaskEvent e) => JsonDocument.Parse(e.PayloadJson!).RootElement;

    // ------------------------------------------------------------------
    // Task 1: tree read, create, rename
    // ------------------------------------------------------------------

    [Test]
    public async Task Create_TopLevel_GetsSortOrder1024_ThenAppends()
    {
        var first = await Sut().Create(Owner, new AdhocFolderCreateModel { Name = "Drift" });
        var second = await Sut().Create(Owner, new AdhocFolderCreateModel { Name = "Vedligehold" });

        Assert.That(first.SortOrder, Is.EqualTo(1024));
        Assert.That(second.SortOrder, Is.EqualTo(2048));
        Assert.That(first.ParentId, Is.Null);
        Assert.That(first.Depth, Is.EqualTo(1));
    }

    [Test]
    public async Task Create_UnderLevel3_CreatesASibling()
    {
        var top = await FolderAsync("Drift");
        var mid = await FolderAsync("Stalde", top.Id);
        var leaf = await FolderAsync("Stald 3", mid.Id);

        var created = await Sut().Create(Owner, new AdhocFolderCreateModel { Name = "Stald 4", ParentId = leaf.Id });

        Assert.That(created.ParentId, Is.EqualTo(mid.Id));
        Assert.That(created.Depth, Is.EqualTo(3));
        Assert.That(created.SortOrder, Is.EqualTo(2048));
    }

    [Test]
    public async Task Create_EmptyOrTooLongName_IsRefused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Sut().Create(Owner, new AdhocFolderCreateModel { Name = "   " }));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Sut().Create(Owner, new AdhocFolderCreateModel { Name = new string('æ', 251) }));
    }

    [Test]
    public async Task Rename_TrimsAndSaves()
    {
        var folder = await FolderAsync("Drift");

        var renamed = await Sut().Rename(Owner, folder.Id, new AdhocFolderRenameModel { Name = "  Øvrig drift  " });

        Assert.That(renamed.Name, Is.EqualTo("Øvrig drift"));
        Assert.That((await ReadFolderAsync(folder.Id)).Name, Is.EqualTo("Øvrig drift"));
    }

    [Test]
    public async Task GetTree_ReturnsDepthAndOpenCounts_WithSubfolderSums()
    {
        var property = await PropertyAsync();
        var top = await FolderAsync("Drift");
        var mid = await FolderAsync("Stalde", top.Id);
        var leaf = await FolderAsync("Stald 3", mid.Id);
        var other = await FolderAsync("Andet", null, 2048);

        await TaskAsync(property, top.Id);
        await TaskAsync(property, mid.Id, AdhocTaskStatus.InProgress);
        await TaskAsync(property, leaf.Id);
        await TaskAsync(property, leaf.Id);
        // Not open, or removed: not counted.
        await TaskAsync(property, leaf.Id, AdhocTaskStatus.Done);
        await TaskAsync(property, leaf.Id, AdhocTaskStatus.Archived);
        await TaskAsync(property, leaf.Id, AdhocTaskStatus.ToDistribute);
        await TaskAsync(property, leaf.Id, removed: true);

        var tree = await Sut().GetTree(Owner);

        Assert.That(tree.Select(f => f.Id), Is.EqualTo(new[] { top.Id, mid.Id, leaf.Id, other.Id }));
        Assert.That(tree.Select(f => f.Depth), Is.EqualTo(new[] { 1, 2, 3, 1 }));
        Assert.That(tree.Select(f => f.OpenCount), Is.EqualTo(new[] { 1, 1, 2, 0 }));
        Assert.That(tree.Select(f => f.OpenCountInclSub), Is.EqualTo(new[] { 4, 3, 2, 0 }));
    }

    [Test]
    public async Task GetTree_OpenCounts_RespectTheCallersScope()
    {
        var a = await PropertyAsync();
        var b = await PropertyAsync();
        var folder = await FolderAsync("Drift");
        await TaskAsync(a, folder.Id);
        await TaskAsync(b, folder.Id);
        await TaskAsync(b, folder.Id);
        var leaderOfA = await LeaderOnAsync(a);

        var tree = await Sut().GetTree(leaderOfA);

        Assert.That(tree.Single().OpenCount, Is.EqualTo(1));
    }

    [Test]
    public async Task Summary_CountsOpenTasksInScope_AllAndNoFolder()
    {
        var a = await PropertyAsync();
        var b = await PropertyAsync();
        var folder = await FolderAsync("Drift");
        var sub = await FolderAsync("Stalde", folder.Id);

        await TaskAsync(a, folder.Id);
        await TaskAsync(a, sub.Id, AdhocTaskStatus.InProgress);
        await TaskAsync(a, null);
        await TaskAsync(a, null, AdhocTaskStatus.InProgress);
        // Not open, or removed: not counted.
        await TaskAsync(a, null, AdhocTaskStatus.Done);
        await TaskAsync(a, null, AdhocTaskStatus.Archived);
        await TaskAsync(a, null, AdhocTaskStatus.ToDistribute);
        await TaskAsync(a, null, removed: true);
        await TaskAsync(a, folder.Id, AdhocTaskStatus.Done);
        // Property b: only an owner sees these.
        await TaskAsync(b, folder.Id);
        await TaskAsync(b, null);

        var owner = await Sut().GetSummary(Owner);
        Assert.That(owner.AllOpenCount, Is.EqualTo(6));
        Assert.That(owner.NoFolderOpenCount, Is.EqualTo(3));

        var leaderOfA = await LeaderOnAsync(a);
        var leader = await Sut().GetSummary(leaderOfA);
        Assert.That(leader.AllOpenCount, Is.EqualTo(4));
        Assert.That(leader.NoFolderOpenCount, Is.EqualTo(2));
    }

    [Test]
    public async Task Summary_WithoutAnyRole_IsRefused()
    {
        var noRole = await NoRoleAsync();

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => Sut().GetSummary(noRole));
    }

    [Test]
    public async Task Employee_CannotCreateOrRename()
    {
        var property = await PropertyAsync();
        var folder = await FolderAsync("Drift");
        var employee = await EmployeeOnAsync(property);

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().Create(employee, new AdhocFolderCreateModel { Name = "Ny" }));
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().Rename(employee, folder.Id, new AdhocFolderRenameModel { Name = "Ny" }));
        Assert.That((await ReadFolderAsync(folder.Id)).Name, Is.EqualTo("Drift"));
    }

    // ------------------------------------------------------------------
    // Task 2: move and reorder (W10, W11)
    // ------------------------------------------------------------------

    [Test]
    public async Task Move_IntoItself_IsRefused()
    {
        var folder = await FolderAsync("Drift");

        var e = await Assert.ThrowsAsync<AdhocFolderValidationException>(() =>
            Sut().Move(Owner, folder.Id, new AdhocFolderMoveModel { ParentId = folder.Id }));

        Assert.That(e!.MessageKey, Is.EqualTo(AdhocFolderValidationException.IntoItself));
    }

    [Test]
    public async Task Move_IntoOwnSubfolder_IsRefused()
    {
        var top = await FolderAsync("Drift");
        var mid = await FolderAsync("Stalde", top.Id);
        var leaf = await FolderAsync("Stald 3", mid.Id);

        var e = await Assert.ThrowsAsync<AdhocFolderValidationException>(() =>
            Sut().Move(Owner, top.Id, new AdhocFolderMoveModel { ParentId = leaf.Id }));

        Assert.That(e!.MessageKey, Is.EqualTo(AdhocFolderValidationException.IntoOwnSubfolder));
        Assert.That((await ReadFolderAsync(top.Id)).ParentId, Is.Null);
    }

    [Test]
    public async Task Move_WouldExceedThreeLevelsWithItsSubtree_IsRefused()
    {
        var target = await FolderAsync("Drift");
        var moved = await FolderAsync("Stalde", null, 2048);
        var child = await FolderAsync("Stald 3", moved.Id);
        await FolderAsync("Boks 1", child.Id);

        var e = await Assert.ThrowsAsync<AdhocFolderValidationException>(() =>
            Sut().Move(Owner, moved.Id, new AdhocFolderMoveModel { ParentId = target.Id }));

        Assert.That(e!.MessageKey, Is.EqualTo(AdhocFolderValidationException.TooDeep));
        Assert.That(e.Args, Is.EqualTo(new object[] { "Stalde" }));
        var after = await ReadFolderAsync(moved.Id);
        Assert.That(after.ParentId, Is.Null);
        Assert.That(after.SortOrder, Is.EqualTo(2048));
    }

    [Test]
    public async Task Move_ToTopLevel_Works()
    {
        var top = await FolderAsync("Drift");
        var child = await FolderAsync("Stalde", top.Id);

        await Sut().Move(Owner, child.Id, new AdhocFolderMoveModel { ParentId = null });

        var after = await ReadFolderAsync(child.Id);
        Assert.That(after.ParentId, Is.Null);
        Assert.That(after.SortOrder, Is.EqualTo(2048));
    }

    [Test]
    public async Task Move_BeforeASibling_OrdersIt()
    {
        var a = await FolderAsync("A", null, 1024);
        var b = await FolderAsync("B", null, 2048);
        var c = await FolderAsync("C", null, 3072);

        await Sut().Move(Owner, c.Id, new AdhocFolderMoveModel { BeforeId = b.Id });

        var tree = await Sut().GetTree(Owner);
        Assert.That(tree.Select(f => f.Id), Is.EqualTo(new[] { a.Id, c.Id, b.Id }));
        Assert.That((await ReadFolderAsync(c.Id)).SortOrder, Is.EqualTo(1536));
    }

    [Test]
    public async Task Reorder_ExhaustedGap_RenumbersSiblings()
    {
        var a = await FolderAsync("A", null, 1024);
        var b = await FolderAsync("B", null, 2048);
        var x = await FolderAsync("X", null, 3072);
        var y = await FolderAsync("Y", null, 4096);

        // Alternately drop X and Y right before B: every move halves the gap between A and B until it is used up.
        for (var i = 0; i < 12; i++)
        {
            var moving = i % 2 == 0 ? x : y;
            await Sut().Move(Owner, moving.Id, new AdhocFolderMoveModel { BeforeId = b.Id });
        }

        var tree = await Sut().GetTree(Owner);
        // The last move was Y (i = 11): A, X, Y, B.
        Assert.That(tree.Select(f => f.Id), Is.EqualTo(new[] { a.Id, x.Id, y.Id, b.Id }));
        Assert.That(tree.Select(f => f.SortOrder), Is.Ordered.Ascending);
        Assert.That(tree.Select(f => f.SortOrder).Distinct().Count(), Is.EqualTo(4));
        Assert.That((await ReadFolderAsync(b.Id)).SortOrder, Is.EqualTo(3072), "the siblings were renumbered");
    }

    [Test]
    public async Task Move_BeforeItselfInPlace_IsANoOp()
    {
        var a = await FolderAsync("A", null, 1024);
        var b = await FolderAsync("B", null, 2048);

        await Sut().Move(Owner, b.Id, new AdhocFolderMoveModel { ParentId = null, BeforeId = b.Id });

        var after = await ReadFolderAsync(b.Id);
        Assert.That(after.SortOrder, Is.EqualTo(2048));
        Assert.That(after.Version, Is.EqualTo(b.Version));
        Assert.That((await Sut().GetTree(Owner)).Select(f => f.Id), Is.EqualTo(new[] { a.Id, b.Id }));
    }

    [Test]
    public async Task Move_BeforeIdOfAnotherParent_IsRefused()
    {
        var top = await FolderAsync("Drift");
        var child = await FolderAsync("Stalde", top.Id);
        var other = await FolderAsync("Andet", null, 2048);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            Sut().Move(Owner, other.Id, new AdhocFolderMoveModel { ParentId = null, BeforeId = child.Id }));
    }

    [Test]
    public async Task Move_DoesNotTouchTaskEditVersion()
    {
        var property = await PropertyAsync();
        var top = await FolderAsync("Drift");
        var child = await FolderAsync("Stalde", null, 2048);
        var task = await TaskAsync(property, child.Id);
        var before = await ReadTaskAsync(task.Id);

        await Sut().Move(Owner, child.Id, new AdhocFolderMoveModel { ParentId = top.Id });

        var after = await ReadTaskAsync(task.Id);
        Assert.That(after.EditVersion, Is.EqualTo(5));
        Assert.That(after.Version, Is.EqualTo(before.Version));
        Assert.That(after.FolderId, Is.EqualTo(child.Id));
    }

    // ------------------------------------------------------------------
    // Task 3: delete a subtree (Q6, O-2)
    // ------------------------------------------------------------------

    [Test]
    public async Task Delete_DryRun_CountsFoldersAndTasks_AndChangesNothing()
    {
        var property = await PropertyAsync();
        var top = await FolderAsync("Drift");
        var child = await FolderAsync("Stalde", top.Id);
        var t1 = await TaskAsync(property, top.Id, AdhocTaskStatus.Done);
        await TaskAsync(property, child.Id);

        var result = await Sut().Delete(Owner, top.Id, true);

        Assert.That(result.DryRun, Is.True);
        Assert.That(result.FolderCount, Is.EqualTo(2));
        Assert.That(result.MovedTaskCount, Is.EqualTo(2));
        Assert.That((await ReadFolderAsync(child.Id)).WorkflowState, Is.Not.EqualTo(Constants.WorkflowStates.Removed));
        Assert.That((await ReadTaskAsync(t1.Id)).FolderId, Is.EqualTo(top.Id));
        Assert.That(await MovedEventsAsync(t1.Id), Is.Empty);
    }

    [Test]
    public async Task Delete_ByOwner_MovesEveryTaskInTheSubtree_OnAnyProperty()
    {
        var mine = await PropertyAsync();
        var theirs = await PropertyAsync();
        var top = await FolderAsync("Drift");
        var child = await FolderAsync("Stalde", top.Id);
        var onMine = await TaskAsync(mine, top.Id);
        var onTheirs = await TaskAsync(theirs, child.Id);

        var result = await Sut().Delete(Owner, top.Id, false);

        Assert.That(result.MovedTaskCount, Is.EqualTo(2));
        Assert.That((await ReadTaskAsync(onMine.Id)).FolderId, Is.Null);
        Assert.That((await ReadTaskAsync(onTheirs.Id)).FolderId, Is.Null);
        Assert.That(await MovedEventsAsync(onTheirs.Id), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Leader_SubtreeOnlyOnOwnProperties_MayRenameMoveAndDelete()
    {
        var mine = await PropertyAsync();
        var top = await FolderAsync("Drift");
        var child = await FolderAsync("Stalde", top.Id);
        var task = await TaskAsync(mine, child.Id);
        var leader = await LeaderOnAsync(mine);

        await Sut().Rename(leader, top.Id, new AdhocFolderRenameModel { Name = "Drift 2" });
        await Sut().Move(leader, child.Id, new AdhocFolderMoveModel { ParentId = null });
        var result = await Sut().Delete(leader, child.Id, false);

        Assert.That((await ReadFolderAsync(top.Id)).Name, Is.EqualTo("Drift 2"));
        Assert.That(result.MovedTaskCount, Is.EqualTo(1));
        Assert.That((await ReadTaskAsync(task.Id)).FolderId, Is.Null);
    }

    [Test]
    public async Task Leader_SubtreeHoldsATaskOnAnotherProperty_IsRefused_AndNothingChanges()
    {
        var mine = await PropertyAsync();
        var theirs = await PropertyAsync();
        var top = await FolderAsync("Drift");
        var child = await FolderAsync("Stalde", top.Id);
        var onMine = await TaskAsync(mine, top.Id);
        var onTheirs = await TaskAsync(theirs, child.Id);
        var leader = await LeaderOnAsync(mine);

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => Sut().Delete(leader, top.Id, true));
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => Sut().Delete(leader, top.Id, false));
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().Rename(leader, top.Id, new AdhocFolderRenameModel { Name = "Taken over" }));
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().Move(leader, top.Id, new AdhocFolderMoveModel { ParentId = null, BeforeId = null }));

        Assert.That((await ReadFolderAsync(top.Id)).Name, Is.EqualTo("Drift"));
        Assert.That((await ReadFolderAsync(child.Id)).WorkflowState, Is.Not.EqualTo(Constants.WorkflowStates.Removed));
        Assert.That((await ReadTaskAsync(onMine.Id)).FolderId, Is.EqualTo(top.Id));
        Assert.That((await ReadTaskAsync(onTheirs.Id)).FolderId, Is.EqualTo(child.Id));
        // A removed task on another property does not block.
        var otherTop = await FolderAsync("Lager");
        await TaskAsync(theirs, otherTop.Id, removed: true);
        Assert.That((await Sut().Delete(leader, otherTop.Id, true)).FolderCount, Is.EqualTo(1));
    }

    [Test]
    public async Task Delete_WritesOneMovedToFolderEventPerTask_WithEmptyToPath()
    {
        var property = await PropertyAsync();
        var top = await FolderAsync("Drift");
        var task = await TaskAsync(property, top.Id);

        await Sut().Delete(Owner, top.Id, false);

        var events = await MovedEventsAsync(task.Id);
        Assert.That(events, Has.Count.EqualTo(1));
        var payload = Payload(events[0]);
        Assert.That(payload.GetProperty("fromFolderId").GetInt32(), Is.EqualTo(top.Id));
        Assert.That(payload.GetProperty("toFolderId").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(payload.GetProperty("toPath").GetString(), Is.EqualTo(""));
        Assert.That(events[0].ActorKind, Is.EqualTo(AdhocActorKind.User));
    }

    [Test]
    public async Task Delete_RemovesTheSubtree_SiblingsStay()
    {
        var top = await FolderAsync("Drift");
        var child = await FolderAsync("Stalde", top.Id);
        var grandchild = await FolderAsync("Stald 3", child.Id);
        var sibling = await FolderAsync("Andet", null, 2048);

        var result = await Sut().Delete(Owner, top.Id, false);

        Assert.That(result.FolderCount, Is.EqualTo(3));
        foreach (var id in new[] { top.Id, child.Id, grandchild.Id })
        {
            Assert.That((await ReadFolderAsync(id)).WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
        }

        Assert.That((await Sut().GetTree(Owner)).Select(f => f.Id), Is.EqualTo(new[] { sibling.Id }));
    }

    [Test]
    public async Task Delete_LeavesEditVersionAlone_AndTouchesUpdatedAt()
    {
        var property = await PropertyAsync();
        var top = await FolderAsync("Drift");
        var task = await TaskAsync(property, top.Id);
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await BackendConfigurationPnDbContext!.AdhocTasks.Where(t => t.Id == task.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UpdatedAt, old));
        var before = await ReadTaskAsync(task.Id);

        await Sut().Delete(Owner, top.Id, false);

        var after = await ReadTaskAsync(task.Id);
        Assert.That(after.EditVersion, Is.EqualTo(5));
        Assert.That(after.Version, Is.EqualTo(before.Version));
        Assert.That(after.UpdatedAt, Is.GreaterThan(old));
    }

    [Test]
    public async Task Delete_RemovedFolder_IsNotFound()
    {
        var folder = await FolderAsync("Drift");
        await Sut().Delete(Owner, folder.Id, false);

        await Assert.ThrowsAsync<ArgumentException>(() => Sut().Delete(Owner, folder.Id, false));
    }

    // ------------------------------------------------------------------
    // Task 4: bulk move of tasks
    // ------------------------------------------------------------------

    [Test]
    public async Task BulkMove_MovesAndCountsOnlyChangedTasks()
    {
        var property = await PropertyAsync();
        var target = await FolderAsync("Drift");
        var already = await TaskAsync(property, target.Id);
        var loose = await TaskAsync(property, null);

        var result = await Sut().MoveTasks(Owner,
            new AdhocTasksMoveModel { TaskIds = [already.Id, loose.Id, loose.Id], FolderId = target.Id });

        Assert.That(result.Moved, Is.EqualTo(1));
        Assert.That((await ReadTaskAsync(loose.Id)).FolderId, Is.EqualTo(target.Id));
        Assert.That(await MovedEventsAsync(already.Id), Is.Empty);
    }

    [Test]
    public async Task BulkMove_OneTaskOutsideScope_RefusesAll()
    {
        var mine = await PropertyAsync();
        var theirs = await PropertyAsync();
        var target = await FolderAsync("Drift");
        var ok = await TaskAsync(mine, null);
        var outside = await TaskAsync(theirs, null);
        var leader = await LeaderOnAsync(mine);

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => Sut().MoveTasks(leader,
            new AdhocTasksMoveModel { TaskIds = [ok.Id, outside.Id], FolderId = target.Id }));

        Assert.That((await ReadTaskAsync(ok.Id)).FolderId, Is.Null);
        Assert.That(await MovedEventsAsync(ok.Id), Is.Empty);
    }

    [Test]
    public async Task BulkMove_ToNull_IsUdenMappe()
    {
        var property = await PropertyAsync();
        var folder = await FolderAsync("Drift");
        var task = await TaskAsync(property, folder.Id);

        var result = await Sut().MoveTasks(Owner, new AdhocTasksMoveModel { TaskIds = [task.Id], FolderId = null });

        Assert.That(result.Moved, Is.EqualTo(1));
        Assert.That((await ReadTaskAsync(task.Id)).FolderId, Is.Null);
    }

    [Test]
    public async Task BulkMove_WritesEventWithPath_AndDoesNotBumpEditVersion()
    {
        var property = await PropertyAsync();
        var top = await FolderAsync("Drift");
        var leaf = await FolderAsync("Stalde", top.Id);
        var task = await TaskAsync(property, null);
        var before = await ReadTaskAsync(task.Id);

        await Sut().MoveTasks(Owner, new AdhocTasksMoveModel { TaskIds = [task.Id], FolderId = leaf.Id });

        var events = await MovedEventsAsync(task.Id);
        Assert.That(events, Has.Count.EqualTo(1));
        var payload = Payload(events[0]);
        Assert.That(payload.GetProperty("toPath").GetString(), Is.EqualTo("Drift › Stalde"));
        Assert.That(payload.GetProperty("toFolderId").GetInt32(), Is.EqualTo(leaf.Id));
        Assert.That(payload.GetProperty("fromFolderId").ValueKind, Is.EqualTo(JsonValueKind.Null));
        var after = await ReadTaskAsync(task.Id);
        Assert.That(after.EditVersion, Is.EqualTo(5));
        Assert.That(after.Version, Is.EqualTo(before.Version));
    }

    [Test]
    public async Task BulkMove_ByAnEmployee_IsRefused_EvenWithNoTasks()
    {
        var property = await PropertyAsync();
        var target = await FolderAsync("Drift");
        var task = await TaskAsync(property, null);
        var employee = await EmployeeOnAsync(property);

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().MoveTasks(employee, new AdhocTasksMoveModel { TaskIds = [task.Id], FolderId = target.Id }));
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().MoveTasks(employee, new AdhocTasksMoveModel { TaskIds = [], FolderId = target.Id }));
        Assert.That((await ReadTaskAsync(task.Id)).FolderId, Is.Null);
    }

    [Test]
    public async Task NoRoleCaller_IsRefused_OnTreeMoveAndDelete()
    {
        var folder = await FolderAsync("Drift");
        var other = await FolderAsync("Andet", null, 2048);
        var nobody = await NoRoleAsync();

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => Sut().GetTree(nobody));
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().Move(nobody, folder.Id, new AdhocFolderMoveModel { ParentId = other.Id }));
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => Sut().Delete(nobody, folder.Id, true));
        Assert.That((await ReadFolderAsync(folder.Id)).ParentId, Is.Null);
    }

    [Test]
    public async Task BulkMove_MissingTask_OrRemovedFolder_IsRefused()
    {
        var property = await PropertyAsync();
        var task = await TaskAsync(property, null);
        var removed = await FolderAsync("Gammel");
        await Sut().Delete(Owner, removed.Id, false);

        // An unknown id is refused like a forbidden one, so existence is never revealed.
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().MoveTasks(Owner, new AdhocTasksMoveModel { TaskIds = [task.Id, 999999] }));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Sut().MoveTasks(Owner, new AdhocTasksMoveModel { TaskIds = [task.Id], FolderId = removed.Id }));
    }
}
