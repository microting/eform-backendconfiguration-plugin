#nullable enable
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using SdkSite = Microting.eForm.Infrastructure.Data.Entities.Site;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

namespace BackendConfiguration.Pn.Integration.Test.LegacyMigration;

/// <summary>
/// The rehearsal test basis for the legacy to Adhoc migrator (roadmap t-migr-rehearsal): seeded WorkorderCase chains
/// run through the whole migrator, covering identity across versions, soft-deleted rows, photo variants, re-runs,
/// null-GroupId families, dry-run parity and assignee mapping. Complements AdhocLegacyMigratorTests, which covers the
/// happy path and the failure seams. The class name starts with "Adhoc", which the integration shard filter already matches.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocLegacyMigrationRehearsalTests : TestBaseSetup
{
    private static readonly byte[] Bytes = [1, 2, 3, 4, 5, 6];

    private sealed class FixedClock(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private FakeAdhocPhotoStorage _storage = new();
    private int _pw;
    private int _propertyId;
    private Microting.eForm.Infrastructure.MicrotingDbContext _sdk = null!;

    [TearDown]
    public async Task DisposeSdk() => await _sdk.DisposeAsync();

    [SetUp]
    public async Task Seed()
    {
        _storage = new FakeAdhocPhotoStorage();
        _sdk = (await GetCore()).DbContextHelper.GetDbContext();
        await LegacySeed.CleanLegacyAsync(BackendConfigurationPnDbContext!);
        await AdhocTestKit.CleanAdhocAsync(BackendConfigurationPnDbContext!);
        (_pw, _propertyId, _) = await LegacySeed.WorkerAsync(BackendConfigurationPnDbContext!);
    }

    private AdhocLegacyMigrator Sut() =>
        new(BackendConfigurationPnDbContext!, _sdk, _storage, new FixedClock(LegacySeed.Now));

    private Task<AdhocLegacyMigrationReport> RunAsync(bool dryRun = false) =>
        Sut().RunAsync(dryRun, CancellationToken.None);

    private async Task<SdkSite> SiteAsync(string name, string workflowState = Constants.WorkflowStates.Created)
    {
        var language = await _sdk.Languages.FirstAsync();
        var site = new SdkSite { Name = name, LanguageId = language.Id, WorkflowState = workflowState };
        await _sdk.Sites.AddAsync(site);
        await _sdk.SaveChangesAsync();
        return site;
    }

    private static string UniqueName(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..24];

    /// <summary>A legacy photo; the original and/or the _700_ object is stored under the key the copier reads.</summary>
    private async Task<SdkUploadedData> PhotoAsync(string extension = ".jpg", bool original = true, bool big = false)
    {
        var legacy = new SdkUploadedData
        {
            Checksum = "abc123checksum",
            FileName = "legacy" + extension,
            FileLocation = "",
            Extension = extension,
        };
        await legacy.Create(_sdk);
        if (original)
        {
            await _storage.PutAsync($"{legacy.Id}_{legacy.Checksum}{extension}", new MemoryStream(Bytes));
        }

        if (big)
        {
            await _storage.PutAsync($"{legacy.Id}_700_{legacy.Checksum}{extension}", new MemoryStream(Bytes));
        }

        return legacy;
    }

    private async Task<WorkorderCase> RowWithPhotosAsync(params SdkUploadedData[] photos)
    {
        var db = BackendConfigurationPnDbContext!;
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        foreach (var photo in photos)
        {
            await LegacySeed.ImageAsync(db, row.Id, photo.Id);
        }

        return row;
    }

    private async Task<AdhocTaskEntity> TaskOfAsync(WorkorderCase family) =>
        await BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking()
            .SingleAsync(t => t.SourceRef == family.GroupId.ToString());

    private async Task<List<string>> PhotoContentTypesAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocTaskPhotos.AsNoTracking()
            .Where(p => p.AdhocTaskId == taskId).OrderBy(p => p.Id).Select(p => p.ContentType).ToListAsync();

    // ---- identity across versions -------------------------------------------------------------------------------

    [Test]
    public async Task ChainWhoseTextsChangeAcrossVersions_MigratesAsOneTask_FromTheNewestVersion()
    {
        var db = BackendConfigurationPnDbContext!;
        var group = Guid.NewGuid();
        var root = await LegacySeed.RowAsync(db, _pw, groupId: group, leading: false, description: "Old title");
        var middle = await LegacySeed.RowAsync(db, _pw, groupId: group, parent: root, leading: false,
            description: "Middle title");
        var newest = await LegacySeed.RowAsync(db, _pw, groupId: group, parent: middle,
            description: "Newest title\nSecond line");
        root.SelectedAreaName = "Old area";
        root.LastUpdatedByName = "Pat One";
        root.LastAssignedToName = "Old Person";
        middle.SelectedAreaName = "Middle area";
        middle.LastUpdatedByName = "Pat Two";
        middle.LastAssignedToName = "Middle Person";
        newest.SelectedAreaName = "New area";
        newest.CreatedByName = "Jane Doe";
        await db.SaveChangesAsync();

        var report = await RunAsync();

        Assert.That(report.Migrated, Is.EqualTo(1));
        Assert.That(await db.AdhocTasks.CountAsync(), Is.EqualTo(1), "three versions are one task, not three");
        var task = await TaskOfAsync(newest);
        Assert.That(task.Title, Is.EqualTo("Newest title"));
        Assert.That(task.Description, Is.EqualTo("Newest title\nSecond line"));
        Assert.That(task.CreatedByName, Is.EqualTo("Jane Doe"));
        Assert.That(await db.AdhocAreas.AsNoTracking().Select(a => a.Name).ToListAsync(),
            Is.EqualTo(new[] { "New area" }), "an older version's area name never becomes an area");
        Assert.That(await db.AdhocTaskAssignments.CountAsync(), Is.Zero, "older versions' assignee names are ignored");
        Assert.That(report.AssigneesUnresolved, Is.Zero);
        var events = await db.AdhocTaskEvents.AsNoTracking().Where(e => e.AdhocTaskId == task.Id)
            .OrderBy(e => e.Id).ToListAsync();
        Assert.That(events.Select(e => e.Type),
            Is.EqualTo(new[] { AdhocEventType.Created, AdhocEventType.Edited, AdhocEventType.Edited }));
        Assert.That(events.Skip(1).Select(e => e.ActorName), Is.EqualTo(new[] { "Pat One", "Pat Two" }),
            "one Edited event per older generation, oldest first");
    }

    [Test]
    public async Task TwoFamilies_WithTheSameTitleAndNames_AreTwoTasks()
    {
        var db = BackendConfigurationPnDbContext!;
        var a = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid(), description: "Fix the gate");
        var b = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid(), description: "Fix the gate");

        var report = await RunAsync();

        Assert.That(report.Migrated, Is.EqualTo(2));
        Assert.That((await TaskOfAsync(a)).Id, Is.Not.EqualTo((await TaskOfAsync(b)).Id),
            "identity is the GroupId, never the title or the names");
    }

    [Test]
    public async Task OneGroupId_OnRowsOfTwoPropertyWorkers_TakesThePropertyFromTheNewestRow()
    {
        var db = BackendConfigurationPnDbContext!;
        var other = await LegacySeed.WorkerAsync(db);
        var group = Guid.NewGuid();
        var root = await LegacySeed.RowAsync(db, _pw, groupId: group, leading: false);
        var newest = await LegacySeed.RowAsync(db, other.PropertyWorkerId, groupId: group, parent: root);
        Assume.That(_propertyId, Is.Not.EqualTo(other.PropertyId));

        var report = await RunAsync();

        Assert.That(report.Migrated, Is.EqualTo(1));
        Assert.That((await TaskOfAsync(newest)).PropertyId, Is.EqualTo(other.PropertyId));
    }

    // ---- soft-deleted rows --------------------------------------------------------------------------------------

    [Test]
    public async Task RemovedMiddleGeneration_IsNotAnEditedEvent_AndTheFamilyStillMigrates()
    {
        var db = BackendConfigurationPnDbContext!;
        var group = Guid.NewGuid();
        var root = await LegacySeed.RowAsync(db, _pw, groupId: group, leading: false);
        var middle = await LegacySeed.RowAsync(db, _pw, groupId: group, parent: root, leading: false,
            workflowState: Constants.WorkflowStates.Removed);
        var newest = await LegacySeed.RowAsync(db, _pw, groupId: group, parent: middle);

        var report = await RunAsync();

        Assert.That(report.Migrated, Is.EqualTo(1));
        var task = await TaskOfAsync(newest);
        Assert.That(await db.AdhocTaskEvents.Where(e => e.AdhocTaskId == task.Id).OrderBy(e => e.Id)
                .Select(e => e.Type).ToListAsync(),
            Is.EqualTo(new[] { AdhocEventType.Created, AdhocEventType.Edited }),
            "only the live root counts as an older generation");
    }

    [Test]
    public async Task RemovedNewestLeadingRow_TakesTheWholeFamilyOutOfScope()
    {
        var db = BackendConfigurationPnDbContext!;
        var group = Guid.NewGuid();
        var root = await LegacySeed.RowAsync(db, _pw, groupId: group, leading: false);
        await LegacySeed.RowAsync(db, _pw, groupId: group, parent: root,
            workflowState: Constants.WorkflowStates.Removed);

        var report = await RunAsync();

        Assert.That(report.Migrated, Is.Zero);
        Assert.That(report.Failed, Is.Zero);
        Assert.That(report.InScopeOpen + report.InScopeDone, Is.Zero);
        Assert.That(await db.AdhocTasks.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task RemovedDuplicateLeadingRow_IsIgnored_NotFlaggedAsDuplicate()
    {
        var db = BackendConfigurationPnDbContext!;
        var group = Guid.NewGuid();
        var root = await LegacySeed.RowAsync(db, _pw, groupId: group, leading: false);
        var live = await LegacySeed.RowAsync(db, _pw, groupId: group, parent: root, description: "Live one");
        await LegacySeed.RowAsync(db, _pw, groupId: group, parent: root, description: "Deleted twin",
            workflowState: Constants.WorkflowStates.Removed);

        var report = await RunAsync();

        Assert.That(report.Migrated, Is.EqualTo(1));
        Assert.That(report.DuplicateLeadingLegacyIds, Is.Empty);
        Assert.That((await TaskOfAsync(live)).Title, Is.EqualTo("Live one"));
    }

    [Test]
    public async Task RemovedPhotoRows_AreNotCopied()
    {
        var db = BackendConfigurationPnDbContext!;
        var kept = await PhotoAsync();
        var deleted = await PhotoAsync();
        var row = await RowWithPhotosAsync(kept, deleted);
        var putsBefore = _storage.PutCount;
        await db.WorkorderCaseImages.Where(i => i.UploadedDataId == deleted.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.WorkflowState, Constants.WorkflowStates.Removed));

        var report = await RunAsync();

        Assert.That(report.PhotosCopied, Is.EqualTo(1));
        Assert.That(report.PhotosFailed, Is.Zero);
        Assert.That(_storage.PutCount - putsBefore, Is.EqualTo(1), "only the live photo is copied");
        Assert.That(await PhotoContentTypesAsync((await TaskOfAsync(row)).Id), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task RemovedProperty_ListsTheFamilyAsInvalid_AndWritesNothing()
    {
        var db = BackendConfigurationPnDbContext!;
        var other = await LegacySeed.WorkerAsync(db);
        var row = await LegacySeed.RowAsync(db, other.PropertyWorkerId, groupId: Guid.NewGuid());
        await db.Properties.Where(p => p.Id == other.PropertyId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.WorkflowState, Constants.WorkflowStates.Removed));

        var report = await RunAsync();

        Assert.That(report.InvalidPropertyWorker, Is.EqualTo(1));
        Assert.That(report.InvalidPropertyWorkerLegacyIds, Is.EqualTo(new[] { row.Id }));
        Assert.That(await db.AdhocTasks.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task AMigratedTask_ThatWasSoftDeletedInAdhoc_IsNotMigratedAgain()
    {
        var db = BackendConfigurationPnDbContext!;
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        await RunAsync();
        await db.AdhocTasks.ExecuteUpdateAsync(s => s.SetProperty(t => t.WorkflowState,
            Constants.WorkflowStates.Removed));

        var again = await RunAsync();

        Assert.That(again.Migrated, Is.Zero);
        Assert.That(again.SkippedExisting, Is.EqualTo(1));
        Assert.That(await db.AdhocTasks.CountAsync(t => t.SourceRef == row.GroupId.ToString()), Is.EqualTo(1),
            "a task the user deleted after the migration stays deleted");
    }

    // ---- photos -------------------------------------------------------------------------------------------------

    [TestCase(".JPG", "image/jpeg")]
    [TestCase(".Jpeg", "image/jpeg")]
    [TestCase(".PNG", "image/png")]
    public async Task UpperCaseExtension_IsCopiedFromTheOriginalKey_AndStoredLowerCase(string extension, string contentType)
    {
        var photo = await PhotoAsync(extension);
        var row = await RowWithPhotosAsync(photo);

        var report = await RunAsync();

        Assert.That(report.PhotosCopied, Is.EqualTo(1));
        Assert.That(report.PhotosFailed, Is.Zero);
        var task = await TaskOfAsync(row);
        var photoRow = await BackendConfigurationPnDbContext!.AdhocTaskPhotos.AsNoTracking()
            .SingleAsync(p => p.AdhocTaskId == task.Id);
        Assert.That(photoRow.ContentType, Is.EqualTo(contentType));
        var copy = await _sdk.UploadedDatas.AsNoTracking().SingleAsync(u => u.Id == photoRow.UploadedDataId);
        Assert.That(copy.Extension, Is.EqualTo(extension.ToLowerInvariant()));
        Assert.That(copy.FileName, Does.EndWith(extension.ToLowerInvariant()));
    }

    [Test]
    public async Task PresentMissingAnd700Photos_InOneFamily_CopyWhatExistsAndListTheRest()
    {
        var present = await PhotoAsync();
        var missing = await PhotoAsync(original: false);
        var fallback = await PhotoAsync(".png", original: false, big: true);
        var row = await RowWithPhotosAsync(present, missing, fallback);

        var report = await RunAsync();

        Assert.That(report.Migrated, Is.EqualTo(1));
        Assert.That(report.Failed, Is.Zero);
        Assert.That(report.PhotosCopied, Is.EqualTo(2));
        Assert.That(report.PhotosFailed, Is.EqualTo(1));
        Assert.That(report.FailedPhotoLegacyIds, Is.EqualTo(new[] { missing.Id }));
        Assert.That(await PhotoContentTypesAsync((await TaskOfAsync(row)).Id),
            Is.EqualTo(new[] { "image/jpeg", "image/png" }), "the photos keep their legacy order");
    }

    [Test]
    public async Task APhotoOnSeveralGenerations_IsCopiedOnce_AndAPhotoOnlyOnAnOlderGeneration_IsCarried()
    {
        var db = BackendConfigurationPnDbContext!;
        var shared = await PhotoAsync();
        var oldOnly = await PhotoAsync(".png");
        var group = Guid.NewGuid();
        var root = await LegacySeed.RowAsync(db, _pw, groupId: group, leading: false);
        var newest = await LegacySeed.RowAsync(db, _pw, groupId: group, parent: root);
        await LegacySeed.ImageAsync(db, root.Id, oldOnly.Id);
        await LegacySeed.ImageAsync(db, root.Id, shared.Id);
        await LegacySeed.ImageAsync(db, newest.Id, shared.Id);
        var putsBefore = _storage.PutCount;

        var report = await RunAsync();

        Assert.That(report.PhotosCopied, Is.EqualTo(2));
        Assert.That(_storage.PutCount - putsBefore, Is.EqualTo(2), "one copy per distinct legacy photo");
        Assert.That(await PhotoContentTypesAsync((await TaskOfAsync(newest)).Id), Has.Count.EqualTo(2));
    }

    [Test]
    public async Task TheLegacyPhotoRowsAndObjects_AreLeftAsTheyWere()
    {
        var photo = await PhotoAsync();
        await RowWithPhotosAsync(photo);
        var before = await _sdk.UploadedDatas.AsNoTracking().SingleAsync(u => u.Id == photo.Id);

        await RunAsync();

        var after = await _sdk.UploadedDatas.AsNoTracking().SingleAsync(u => u.Id == photo.Id);
        Assert.That(after.FileName, Is.EqualTo(before.FileName));
        Assert.That(after.Version, Is.EqualTo(before.Version));
        Assert.That(after.WorkflowState, Is.EqualTo(before.WorkflowState));
        await using var original = await _storage.GetAsync($"{photo.Id}_{photo.Checksum}{photo.Extension}");
        Assert.That(original, Is.Not.Null);
    }

    // ---- re-runs and dry-runs -----------------------------------------------------------------------------------

    [Test]
    public async Task PartialRun_WithChainsAndPhotos_ThenRerun_LeavesNoDuplicateRowsOfAnyKind()
    {
        var db = BackendConfigurationPnDbContext!;
        var families = new List<WorkorderCase>();
        for (var i = 0; i < 3; i++)
        {
            var group = Guid.NewGuid();
            var root = await LegacySeed.RowAsync(db, _pw, groupId: group, leading: false);
            var newest = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Ordered, group, root);
            await LegacySeed.ImageAsync(db, newest.Id, (await PhotoAsync()).Id);
            families.Add(newest);
        }

        var writes = 0;
        var interrupted = Sut();
        interrupted.AfterWrite = _ => ++writes == 2
            ? throw new InvalidOperationException("boom")
            : Task.CompletedTask;

        var first = await interrupted.RunAsync(false, CancellationToken.None);

        Assert.That(first.Migrated, Is.EqualTo(2));
        Assert.That(first.Failed, Is.EqualTo(1));
        Assert.That(first.OrphanPhotoUploadIds, Has.Count.EqualTo(1), "the rolled-back family's photo copy is listed");

        var second = await RunAsync();

        Assert.That(second.Migrated, Is.EqualTo(1));
        Assert.That(second.SkippedExisting, Is.EqualTo(2));
        Assert.That(second.Failed, Is.Zero);
        Assert.That(await db.AdhocTasks.CountAsync(), Is.EqualTo(3));
        Assert.That(await db.AdhocTaskPhotos.CountAsync(), Is.EqualTo(3));
        Assert.That(await db.AdhocTaskEvents.CountAsync(), Is.EqualTo(6), "Created and one Edited per family");
        Assert.That(await db.AdhocTaskComments.CountAsync(), Is.EqualTo(3), "one Bestilt comment per family");
        foreach (var family in families)
        {
            Assert.That(await db.AdhocTasks.CountAsync(t => t.ClientRequestId == "legacy:" + family.GroupId),
                Is.EqualTo(1));
        }

        var third = await RunAsync();
        Assert.That(third.Migrated, Is.Zero);
        Assert.That(third.SkippedExisting, Is.EqualTo(3));
        Assert.That(await db.AdhocTaskPhotos.CountAsync(), Is.EqualTo(3));
    }

    [Test]
    public async Task DryRun_ReportsTheSameCountsAsTheRealRun_AndTheRealRunStillMigratesEverything()
    {
        var db = BackendConfigurationPnDbContext!;
        var site = await SiteAsync(UniqueName("Crew"));
        var a = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        a.SelectedAreaName = "Barn";
        a.LastAssignedToName = site.Name;
        var b = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Completed, Guid.NewGuid());
        b.SelectedAreaName = "Barn";
        var c = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        c.LastAssignedToName = "Nobody Known";
        await db.SaveChangesAsync();
        await RowWithPhotosAsync(await PhotoAsync());
        var puts = _storage.PutCount;
        var uploads = await _sdk.UploadedDatas.CountAsync();

        var dry = await RunAsync(dryRun: true);

        Assert.That(await db.AdhocTasks.CountAsync(), Is.Zero);
        Assert.That(await db.AdhocAreas.CountAsync(), Is.Zero);
        Assert.That(await db.AdhocTaskEvents.CountAsync(), Is.Zero);
        Assert.That(await db.AdhocTaskPhotos.CountAsync(), Is.Zero);
        Assert.That(_storage.PutCount, Is.EqualTo(puts));
        Assert.That(await _sdk.UploadedDatas.CountAsync(), Is.EqualTo(uploads));

        var real = await RunAsync();

        Assert.That(real.Migrated, Is.EqualTo(dry.Migrated));
        Assert.That(real.AreasCreated, Is.EqualTo(dry.AreasCreated).And.EqualTo(1));
        Assert.That(real.AssigneesUnresolved, Is.EqualTo(dry.AssigneesUnresolved).And.EqualTo(1));
        Assert.That(real.UnresolvedAssigneeLegacyIds, Is.EqualTo(dry.UnresolvedAssigneeLegacyIds));
        Assert.That(real.InScopeOpen, Is.EqualTo(dry.InScopeOpen));
        Assert.That(real.InScopeDone, Is.EqualTo(dry.InScopeDone));
    }

    // ---- null GroupId -------------------------------------------------------------------------------------------

    [Test]
    public async Task NullGroupIdFamilies_AreAllListed_InDryAndRealRuns_AndGroupedFamiliesStillMigrate()
    {
        var db = BackendConfigurationPnDbContext!;
        var pendingA = await LegacySeed.RowAsync(db, _pw);
        var pendingB = await LegacySeed.RowAsync(db, _pw);
        var photo = await PhotoAsync();
        await LegacySeed.ImageAsync(db, pendingB.Id, photo.Id);
        var grouped = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        var puts = _storage.PutCount;

        var dry = await RunAsync(dryRun: true);
        var real = await RunAsync();

        foreach (var report in new[] { dry, real })
        {
            Assert.That(report.PendingGroupId, Is.EqualTo(2));
            Assert.That(report.PendingGroupIdLegacyIds, Is.EquivalentTo(new[] { pendingA.Id, pendingB.Id }));
            Assert.That(report.Migrated, Is.EqualTo(1));
            Assert.That(report.Failed, Is.Zero);
        }

        Assert.That(await db.AdhocTasks.CountAsync(), Is.EqualTo(1));
        Assert.That((await TaskOfAsync(grouped)).Source, Is.EqualTo(AdhocTaskSource.Legacy));
        Assert.That(await db.AdhocTasks.CountAsync(t => t.SourceRef == Guid.Empty.ToString()), Is.Zero,
            "an empty GroupId is never written as identity");
        Assert.That(_storage.PutCount, Is.EqualTo(puts), "a pending family's photos are not copied");
    }

    // ---- assignee mapping ---------------------------------------------------------------------------------------

    [Test]
    public async Task Assignee_FromAUniqueSiteName_WhenNoSiteIdIsStored()
    {
        var db = BackendConfigurationPnDbContext!;
        var site = await SiteAsync(UniqueName("Crew"));
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        row.LastAssignedToName = site.Name;
        await db.SaveChangesAsync();

        var report = await RunAsync();

        Assert.That(report.AssigneesUnresolved, Is.Zero);
        var task = await TaskOfAsync(row);
        Assert.That(await db.AdhocTaskAssignments.Where(a => a.AdhocTaskId == task.Id).Select(a => a.WorkerId)
            .ToListAsync(), Is.EqualTo(new[] { site.Id }));
    }

    [Test]
    public async Task Assignee_TheStoredSiteId_WinsOverAConflictingName()
    {
        var db = BackendConfigurationPnDbContext!;
        var named = await SiteAsync(UniqueName("Crew"));
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        row.AssignedToSdkSiteId = AdhocTestKit.NextSiteId();
        row.LastAssignedToName = named.Name;
        await db.SaveChangesAsync();

        await RunAsync();

        var task = await TaskOfAsync(row);
        Assert.That(await db.AdhocTaskAssignments.Where(a => a.AdhocTaskId == task.Id).Select(a => a.WorkerId)
            .ToListAsync(), Is.EqualTo(new[] { row.AssignedToSdkSiteId!.Value }));
    }

    [Test]
    public async Task Assignee_ASiteIdOfZero_FallsBackToTheName()
    {
        var db = BackendConfigurationPnDbContext!;
        var site = await SiteAsync(UniqueName("Crew"));
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        row.AssignedToSdkSiteId = 0;
        row.LastAssignedToName = site.Name;
        await db.SaveChangesAsync();

        await RunAsync();

        var task = await TaskOfAsync(row);
        Assert.That(await db.AdhocTaskAssignments.Where(a => a.AdhocTaskId == task.Id)
            .Select(a => a.WorkerId).ToListAsync(), Is.EqualTo(new[] { site.Id }));
    }

    [Test]
    public async Task Assignee_ANameSharedByTwoSites_IsUnresolved_NotGuessed()
    {
        var db = BackendConfigurationPnDbContext!;
        var shared = UniqueName("Twin");
        await SiteAsync(shared);
        await SiteAsync(shared);
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        row.LastAssignedToName = shared;
        await db.SaveChangesAsync();

        var report = await RunAsync();

        Assert.That(report.Migrated, Is.EqualTo(1));
        Assert.That(report.UnresolvedAssigneeLegacyIds, Is.EqualTo(new[] { row.Id }));
        Assert.That(await db.AdhocTaskAssignments.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Assignee_ANameOfARemovedSite_IsUnresolved()
    {
        var db = BackendConfigurationPnDbContext!;
        var gone = await SiteAsync(UniqueName("Gone"), Constants.WorkflowStates.Removed);
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        row.LastAssignedToName = gone.Name;
        await db.SaveChangesAsync();

        var report = await RunAsync();

        Assert.That(report.UnresolvedAssigneeLegacyIds, Is.EqualTo(new[] { row.Id }));
        Assert.That(await db.AdhocTaskAssignments.CountAsync(), Is.Zero);
    }

}
