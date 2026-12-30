#nullable enable
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Integration.Test.LegacyMigration;

[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class LegacyTaskReaderTests : TestBaseSetup
{
    private int _pw;
    private LegacyTaskReader Sut => new(BackendConfigurationPnDbContext!);

    [SetUp]
    public async Task Seed()
    {
        await LegacySeed.CleanLegacyAsync(BackendConfigurationPnDbContext!);
        _pw = (await LegacySeed.WorkerAsync(BackendConfigurationPnDbContext!)).PropertyWorkerId;
    }

    private Task<IReadOnlyList<LegacyFamily>> ReadAsync() => Sut.ReadInScopeAsync(CancellationToken.None);

    [Test]
    public async Task WebRootWithThreeGenerations_GivesOneFamily_WithNewestLeading()
    {
        var group = Guid.NewGuid();
        var (root, middle, newest) = await LegacySeed.WebChainAsync(BackendConfigurationPnDbContext!, _pw, group);

        var families = await ReadAsync();

        Assert.That(families, Has.Count.EqualTo(1));
        var f = families[0];
        Assert.That(f.GroupId, Is.EqualTo(group));
        Assert.That(f.Leading.Id, Is.EqualTo(newest.Id));
        Assert.That(f.Root.Id, Is.EqualTo(root.Id));
        Assert.That(f.OlderGenerations.Select(x => x.Id), Is.EqualTo(new[] { root.Id, middle.Id }));
        Assert.That(f.HadDuplicateLeading, Is.False);
    }

    [Test]
    public async Task DeviceIntakeOngoingCompleted_GivesTheCompletedLeading()
    {
        var db = BackendConfigurationPnDbContext!;
        var group = Guid.NewGuid();
        var intake = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.NewTask, group, leading: false, caseId: 0);
        var ongoing = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Ongoing, group, intake, leading: false);
        var done = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Completed, group, ongoing);

        var families = await ReadAsync();

        Assert.That(families, Has.Count.EqualTo(1));
        Assert.That(families[0].Leading.Id, Is.EqualTo(done.Id));
        Assert.That(families[0].Root.Id, Is.EqualTo(intake.Id));
        Assert.That(families[0].OlderGenerations.Select(x => x.Id), Is.EqualTo(new[] { ongoing.Id }),
            "the intake placeholder is not a generation");
    }

    [Test]
    public async Task NewTaskPlaceholders_AreExcluded()
    {
        await LegacySeed.RowAsync(BackendConfigurationPnDbContext!, _pw, CaseStatusesEnum.NewTask,
            Guid.NewGuid(), leading: true, caseId: 0);

        Assert.That(await ReadAsync(), Is.Empty);
    }

    [Test]
    public async Task RemovedFamilies_AreExcluded()
    {
        var db = BackendConfigurationPnDbContext!;
        var group = Guid.NewGuid();
        await LegacySeed.RowAsync(db, _pw, groupId: group, workflowState: Constants.WorkflowStates.Removed);

        Assert.That(await ReadAsync(), Is.Empty);
    }

    [Test]
    public async Task CompletedAndOpenTasks_AreInScope_WhateverTheirAge()
    {
        var db = BackendConfigurationPnDbContext!;
        var recent = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Completed, Guid.NewGuid(),
            updatedAt: LegacySeed.Now.AddMonths(-1));
        var thirteenMonths = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Completed, Guid.NewGuid(),
            updatedAt: LegacySeed.Now.AddMonths(-13));
        var tenYears = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Completed, Guid.NewGuid(),
            updatedAt: LegacySeed.Now.AddYears(-10));
        var oldOpen = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Ongoing, Guid.NewGuid(),
            updatedAt: LegacySeed.Now.AddMonths(-30));

        var ids = (await ReadAsync()).Select(f => f.Leading.Id).ToList();

        Assert.That(ids, Is.EquivalentTo(new[] { recent.Id, thirteenMonths.Id, tenYears.Id, oldOpen.Id }),
            "every live task family migrates, however long ago it was completed");
    }

    [Test]
    public async Task OrderedAndAwaiting_AreInScope()
    {
        var db = BackendConfigurationPnDbContext!;
        var a = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Ordered, Guid.NewGuid());
        var b = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Awaiting, Guid.NewGuid());

        Assert.That((await ReadAsync()).Select(f => f.Leading.Id), Is.EquivalentTo(new[] { a.Id, b.Id }));
    }

    [Test]
    public async Task NullGroupId_FamiliesAreGroupedLikeTheBackfillRule_AndFlaggedPending()
    {
        var db = BackendConfigurationPnDbContext!;
        // Web chain without GroupIds: one family.
        var root = await LegacySeed.RowAsync(db, _pw, leading: false);
        var child = await LegacySeed.RowAsync(db, _pw, parent: root, leading: false);
        var web = await LegacySeed.RowAsync(db, _pw, parent: child);
        // Device intake boundary (not leading, CaseId 0, has children) hanging under the web leading row:
        // its descendants are a separate family.
        var intake = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.NewTask, parent: web, leading: false, caseId: 0);
        var device = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Ongoing, parent: intake);

        var families = await ReadAsync();

        Assert.That(families.Select(f => f.Leading.Id), Is.EquivalentTo(new[] { web.Id, device.Id }));
        Assert.That(families.All(f => f.PendingGroupId && f.GroupId == Guid.Empty), Is.True);
        Assert.That(families.Single(f => f.Leading.Id == web.Id).OlderGenerations, Has.Count.EqualTo(2));
        Assert.That(families.Single(f => f.Leading.Id == device.Id).Root.Id, Is.EqualTo(intake.Id));
    }

    [Test]
    public async Task NullGroupIdChildren_UnderARowWithAGroupId_InheritItAndAreNotPending()
    {
        var db = BackendConfigurationPnDbContext!;
        var group = Guid.NewGuid();
        var root = await LegacySeed.RowAsync(db, _pw, groupId: group, leading: false);
        var web = await LegacySeed.RowAsync(db, _pw, parent: root);

        var family = (await ReadAsync()).Single();

        Assert.That(family.Leading.Id, Is.EqualTo(web.Id));
        Assert.That(family.GroupId, Is.EqualTo(group));
        Assert.That(family.PendingGroupId, Is.False);
    }

    [Test]
    public async Task LeadingRowWithARemovedPropertyWorker_IsFlaggedInvalid()
    {
        var db = BackendConfigurationPnDbContext!;
        await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        await db.PropertyWorkers.Where(x => x.Id == _pw)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));

        Assert.That((await ReadAsync()).Single().InvalidPropertyWorker, Is.True);
    }

    [Test]
    public async Task OnlyGroupId_ReadsJustThatFamily()
    {
        var db = BackendConfigurationPnDbContext!;
        var wanted = Guid.NewGuid();
        await LegacySeed.RowAsync(db, _pw, groupId: wanted);
        await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());

        var families = await Sut.ReadInScopeAsync(CancellationToken.None, wanted);

        Assert.That(families.Select(f => f.GroupId), Is.EqualTo(new[] { wanted }));
    }

    [Test]
    public async Task DuplicateImagesAlongTheChain_AreDeduped()
    {
        var db = BackendConfigurationPnDbContext!;
        var (root, middle, newest) = await LegacySeed.WebChainAsync(db, _pw, Guid.NewGuid());
        await LegacySeed.ImageAsync(db, root.Id, 501);
        await LegacySeed.ImageAsync(db, middle.Id, 501);
        await LegacySeed.ImageAsync(db, middle.Id, 502);
        await LegacySeed.ImageAsync(db, newest.Id, 501);
        await LegacySeed.ImageAsync(db, newest.Id, 502);
        await LegacySeed.ImageAsync(db, newest.Id, 503);

        var family = (await ReadAsync()).Single();

        Assert.That(family.UploadedDataIds, Is.EqualTo(new[] { 501, 502, 503 }));
    }

    [Test]
    public async Task TwoLeadingRowsInNewestGeneration_PicksHighestId_AndFlags()
    {
        var db = BackendConfigurationPnDbContext!;
        var group = Guid.NewGuid();
        var root = await LegacySeed.RowAsync(db, _pw, groupId: group, leading: false);
        await LegacySeed.RowAsync(db, _pw, groupId: group, parent: root);
        var second = await LegacySeed.RowAsync(db, _pw, groupId: group, parent: root);

        var family = (await ReadAsync()).Single();

        Assert.That(family.Leading.Id, Is.EqualTo(second.Id));
        Assert.That(family.HadDuplicateLeading, Is.True);
    }

    [Test]
    public async Task FamilyWhoseNewestGenerationIsAtAnotherProperty_KeepsTheNewestRowsPropertyWorker()
    {
        var db = BackendConfigurationPnDbContext!;
        var other = await LegacySeed.WorkerAsync(db);
        var group = Guid.NewGuid();
        var root = await LegacySeed.RowAsync(db, _pw, groupId: group, leading: false);
        var newest = await LegacySeed.RowAsync(db, other.PropertyWorkerId, groupId: group, parent: root);

        var family = (await ReadAsync()).Single();

        Assert.That(family.Leading.Id, Is.EqualTo(newest.Id));
        Assert.That(family.Leading.PropertyWorker.PropertyId, Is.EqualTo(other.PropertyId));
        Assert.That(family.Root.PropertyWorker.PropertyId, Is.Not.EqualTo(other.PropertyId));
    }

    [Test]
    public async Task Reader_WritesNothing()
    {
        var db = BackendConfigurationPnDbContext!;
        await LegacySeed.WebChainAsync(db, _pw, Guid.NewGuid());
        await LegacySeed.RowAsync(db, _pw, groupId: null);
        var before = await db.WorkorderCases.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.UpdatedAt, x.GroupId, x.WorkflowState, x.Version }).ToListAsync();
        var versionsBefore = await db.WorkorderCaseVersions.CountAsync();

        await ReadAsync();

        var after = await db.WorkorderCases.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.UpdatedAt, x.GroupId, x.WorkflowState, x.Version }).ToListAsync();
        Assert.That(after, Is.EqualTo(before));
        Assert.That(await db.WorkorderCaseVersions.CountAsync(), Is.EqualTo(versionsBefore));
        Assert.That(db.ChangeTracker.HasChanges(), Is.False);
    }
}
