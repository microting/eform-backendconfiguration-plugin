#nullable enable
using System.Text.Json;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

namespace BackendConfiguration.Pn.Integration.Test.LegacyMigration;

[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocLegacyMigratorTests : TestBaseSetup
{
    private static readonly byte[] Bytes = [1, 2, 3, 4, 5, 6];

    private sealed class FixedClock(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private FakeAdhocPhotoStorage _storage = new();
    private int _pw;
    private int _propertyId;
    private int _siteId;
    private Microting.eForm.Infrastructure.MicrotingDbContext _sdk = null!;

    [TearDown]
    public async Task DisposeSdk() => await _sdk.DisposeAsync();

    [SetUp]
    public async Task Seed()
    {
        _storage = new FakeAdhocPhotoStorage();
        // The core's context is brought up to the package model; the seeded 420_SDK.sql alone lags it.
        _sdk = (await GetCore()).DbContextHelper.GetDbContext();
        await LegacySeed.CleanLegacyAsync(BackendConfigurationPnDbContext!);
        await AdhocTestKit.CleanAdhocAsync(BackendConfigurationPnDbContext!);
        (_pw, _propertyId, _siteId) = await LegacySeed.WorkerAsync(BackendConfigurationPnDbContext!);
    }

    private AdhocLegacyMigrator Sut() =>
        new(BackendConfigurationPnDbContext!, _sdk, _storage,
            new FixedClock(LegacySeed.Now));


    private async Task<SdkUploadedData> LegacyPhotoAsync(bool storeBytes = true)
    {
        var legacy = new SdkUploadedData
        {
            Checksum = "abc123checksum",
            FileName = "legacy.jpg",
            FileLocation = "",
            Extension = ".jpg",
        };
        await legacy.Create(_sdk);
        if (storeBytes)
        {
            await _storage.PutAsync($"{legacy.Id}_{legacy.Checksum}.jpg", new MemoryStream(Bytes));
        }

        return legacy;
    }

    /// <summary>A web family (Ordered, area, assignee by site id, one photo) and a done device family.</summary>
    private async Task<(WorkorderCase Web, WorkorderCase Device, SdkUploadedData Photo)> SeedTwoFamiliesAsync()
    {
        var db = BackendConfigurationPnDbContext!;
        var photo = await LegacyPhotoAsync();
        var group = Guid.NewGuid();
        var root = await LegacySeed.RowAsync(db, _pw, groupId: group, leading: false, description: "Old text");
        var web = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Ordered, group, root,
            description: "<div>Repair the north fence</div>", priority: "1");
        web.SelectedAreaName = "North field";
        web.AssignedToSdkSiteId = _siteId;
        await db.SaveChangesAsync();
        await LegacySeed.ImageAsync(db, root.Id, photo.Id);
        await LegacySeed.ImageAsync(db, web.Id, photo.Id);

        var dGroup = Guid.NewGuid();
        var intake = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.NewTask, dGroup, leading: false, caseId: 0);
        var device = await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Completed, dGroup, intake,
            description: "Clean the barn");
        device.CreatedBySdkSiteId = _siteId;
        device.SelectedAreaName = "North field";
        await db.SaveChangesAsync();
        return (web, device, photo);
    }

    private async Task<List<(int Id, DateTime? UpdatedAt, string WorkflowState, int Version)>> LegacySnapshotAsync() =>
        (await BackendConfigurationPnDbContext!.WorkorderCases.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.UpdatedAt, x.WorkflowState, x.Version }).ToListAsync())
        .Select(x => (x.Id, x.UpdatedAt, x.WorkflowState, x.Version)).ToList();

    [Test]
    public async Task DryRun_WritesNothing_AndReportsCounts()
    {
        await SeedTwoFamiliesAsync();
        var db = BackendConfigurationPnDbContext!;
        var uploadedBefore = await _sdk.UploadedDatas.CountAsync();
        var puts = _storage.PutCount;

        var report = await Sut().RunAsync(true, CancellationToken.None);

        Assert.That(report.DryRun, Is.True);
        Assert.That(report.State, Is.EqualTo(AdhocLegacyMigrationState.Done));
        Assert.That(report.InScopeOpen, Is.EqualTo(1));
        Assert.That(report.InScopeDone, Is.EqualTo(1));
        Assert.That(report.Migrated, Is.EqualTo(2));
        Assert.That(report.AreasCreated, Is.EqualTo(1));
        Assert.That(await db.AdhocTasks.CountAsync(), Is.Zero);
        Assert.That(await db.AdhocAreas.CountAsync(), Is.Zero);
        Assert.That(await _sdk.UploadedDatas.CountAsync(), Is.EqualTo(uploadedBefore));
        Assert.That(_storage.PutCount, Is.EqualTo(puts));
    }

    [Test]
    public async Task Run_MigratesEveryFamily_PerMapping()
    {
        var (web, device, photo) = await SeedTwoFamiliesAsync();
        var db = BackendConfigurationPnDbContext!;

        var report = await Sut().RunAsync(false, CancellationToken.None);

        Assert.That(report.Migrated, Is.EqualTo(2));
        Assert.That(report.Failed, Is.Zero);
        Assert.That(report.PhotosCopied, Is.EqualTo(1));
        Assert.That(report.AreasCreated, Is.EqualTo(1));

        var task = await db.AdhocTasks.AsNoTracking().SingleAsync(t => t.SourceRef == web.GroupId.ToString());
        Assert.That(task.Source, Is.EqualTo(AdhocTaskSource.Legacy));
        Assert.That(task.Title, Is.EqualTo("Repair the north fence"));
        Assert.That(task.Description, Is.EqualTo("Repair the north fence"));
        Assert.That(task.Urgent, Is.True);
        Assert.That(task.Status, Is.EqualTo(AdhocTaskStatus.InProgress));
        Assert.That(task.PropertyId, Is.EqualTo(_propertyId));
        Assert.That(task.ClientRequestId, Is.EqualTo("legacy:" + web.GroupId));
        Assert.That(task.CreatedByKind, Is.EqualTo(AdhocActorKind.User));
        var area = await db.AdhocAreas.AsNoTracking().SingleAsync();
        Assert.That(task.AreaId, Is.EqualTo(area.Id));
        Assert.That(area.Name, Is.EqualTo("North field"));

        Assert.That((await db.AdhocTaskAssignments.Where(a => a.AdhocTaskId == task.Id).ToListAsync())
            .Select(a => a.WorkerId), Is.EqualTo(new[] { _siteId }));
        Assert.That(await db.AdhocTaskComments.Where(c => c.AdhocTaskId == task.Id).Select(c => c.Text).ToListAsync(),
            Is.EqualTo(new[] { "Status i Opgavestyring: Bestilt" }));
        var types = await db.AdhocTaskEvents.Where(e => e.AdhocTaskId == task.Id).OrderBy(e => e.Id)
            .Select(e => e.Type).ToListAsync();
        Assert.That(types, Is.EqualTo(new[] { AdhocEventType.Created, AdhocEventType.Edited }));
        Assert.That(await db.AdhocTaskVersions.CountAsync(v => v.AdhocTaskEntityId == task.Id), Is.EqualTo(2),
            "Create plus the CreatedAt reset");
        Assert.That(task.CreatedAt, Is.EqualTo(web.CaseInitiated));

        var photoRow = await db.AdhocTaskPhotos.AsNoTracking().SingleAsync(p => p.AdhocTaskId == task.Id);
        Assert.That(photoRow.UploadedDataId, Is.Not.EqualTo(photo.Id));
        Assert.That(photoRow.ContentType, Is.EqualTo("image/jpeg"));
        var copy = await _sdk.UploadedDatas.AsNoTracking().SingleAsync(u => u.Id == photoRow.UploadedDataId);
        using var ms = new MemoryStream();
        await (await _storage.GetAsync(copy.FileName)).CopyToAsync(ms);
        Assert.That(ms.ToArray(), Is.EqualTo(Bytes));

        var done = await db.AdhocTasks.AsNoTracking().SingleAsync(t => t.SourceRef == device.GroupId.ToString());
        Assert.That(done.Status, Is.EqualTo(AdhocTaskStatus.Done));
        Assert.That(done.Completed, Is.True);
        Assert.That(done.CompletedAt, Is.EqualTo(device.UpdatedAt).Within(TimeSpan.FromSeconds(1)));
        Assert.That(done.CreatedByKind, Is.EqualTo(AdhocActorKind.Worker));
        Assert.That(done.CreatedByWorkerId, Is.EqualTo(_siteId));
        Assert.That(done.AreaId, Is.EqualTo(area.Id), "the area is found, not created twice");
    }

    [Test]
    public async Task Rerun_MigratesZero_SkippedEqualsFamilies()
    {
        await SeedTwoFamiliesAsync();
        await Sut().RunAsync(false, CancellationToken.None);

        var again = await Sut().RunAsync(false, CancellationToken.None);

        Assert.That(again.Migrated, Is.Zero);
        Assert.That(again.SkippedExisting, Is.EqualTo(2));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(), Is.EqualTo(2));
    }

    [Test]
    public async Task Run_DoesNotChangeLegacyRows()
    {
        await SeedTwoFamiliesAsync();
        var db = BackendConfigurationPnDbContext!;
        var before = await LegacySnapshotAsync();
        var images = await db.WorkorderCaseImages.CountAsync();
        var versions = await db.WorkorderCaseVersions.CountAsync();

        await Sut().RunAsync(false, CancellationToken.None);

        Assert.That(await LegacySnapshotAsync(), Is.EqualTo(before));
        Assert.That(await db.WorkorderCaseImages.CountAsync(), Is.EqualTo(images));
        Assert.That(await db.WorkorderCaseVersions.CountAsync(), Is.EqualTo(versions));
    }

    [Test]
    public async Task AreaIsFoundOrCreated_PerProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        var other = await LegacySeed.WorkerAsync(db);
        var existing = new AdhocArea { PropertyId = _propertyId, Name = "Yard" };
        await existing.Create(db);
        (await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid())).SelectedAreaName = "Yard";
        (await LegacySeed.RowAsync(db, other.PropertyWorkerId, groupId: Guid.NewGuid())).SelectedAreaName = "Yard";
        await db.SaveChangesAsync();

        var report = await Sut().RunAsync(false, CancellationToken.None);

        Assert.That(report.AreasCreated, Is.EqualTo(1), "the existing area on the first property is reused");
        var areas = await db.AdhocAreas.AsNoTracking().Where(a => a.Name == "Yard").ToListAsync();
        Assert.That(areas.Select(a => a.PropertyId), Is.EquivalentTo(new[] { _propertyId, other.PropertyId }));
    }

    [Test]
    public async Task MissingPhoto_FamilyStillMigrated_PhotoReported()
    {
        var db = BackendConfigurationPnDbContext!;
        var missing = await LegacyPhotoAsync(storeBytes: false);
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        await LegacySeed.ImageAsync(db, row.Id, missing.Id);

        var report = await Sut().RunAsync(false, CancellationToken.None);

        Assert.That(report.Migrated, Is.EqualTo(1));
        Assert.That(report.Failed, Is.Zero);
        Assert.That(report.PhotosCopied, Is.Zero);
        Assert.That(report.PhotosFailed, Is.EqualTo(1));
        Assert.That(report.FailedPhotoLegacyIds, Is.EqualTo(new[] { missing.Id }));
        Assert.That(await db.AdhocTaskPhotos.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task NoS3_PhotosAreCountedOnce_NotListedAsFailed()
    {
        var db = BackendConfigurationPnDbContext!;
        var photo = await LegacyPhotoAsync();
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        await LegacySeed.ImageAsync(db, row.Id, photo.Id);

        var report = await new AdhocLegacyMigrator(db, _sdk, _storage, new FixedClock(LegacySeed.Now),
            () => Task.FromResult(false)).RunAsync(false, CancellationToken.None);

        Assert.That(report.Migrated, Is.EqualTo(1));
        Assert.That(report.PhotosSkippedNoS3, Is.EqualTo(1));
        Assert.That(report.PhotosFailed, Is.Zero);
        Assert.That(report.FailedPhotoLegacyIds, Is.Empty);
        Assert.That(await db.AdhocTaskPhotos.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task InterruptedRun_ThenRerun_NoDuplicates()
    {
        var db = BackendConfigurationPnDbContext!;
        for (var i = 0; i < 5; i++)
        {
            await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        }

        var writes = 0;
        var sut = Sut();
        sut.AfterWrite = _ =>
        {
            if (++writes == 3)
            {
                throw new InvalidOperationException("boom");
            }

            return Task.CompletedTask;
        };

        var first = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(first.Migrated, Is.EqualTo(4));
        Assert.That(first.Failed, Is.EqualTo(1));
        Assert.That(first.FailedFamilyLegacyIds, Has.Count.EqualTo(1));
        Assert.That(await db.AdhocTasks.CountAsync(), Is.EqualTo(4), "the failed family left no rows");
        Assert.That(await db.AdhocTaskEvents.CountAsync(), Is.EqualTo(4));

        var second = await Sut().RunAsync(false, CancellationToken.None);

        Assert.That(second.Migrated, Is.EqualTo(1));
        Assert.That(second.SkippedExisting, Is.EqualTo(4));
        Assert.That(await db.AdhocTasks.CountAsync(), Is.EqualTo(5));
        Assert.That(await db.AdhocTasks.Select(t => t.SourceRef).Distinct().CountAsync(), Is.EqualTo(5));
    }

    [Test]
    public async Task FamilyChangedDuringRun_IsRetried()
    {
        var db = BackendConfigurationPnDbContext!;
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid(), description: "Fix the gate");
        var attempts = new List<int>();
        var sut = Sut();
        sut.BeforeWrite = async (family, attempt) =>
        {
            attempts.Add(attempt);
            if (attempt == 1)
            {
                await using var other = CreateFreshBackendConfigurationDbContext();
                await other.WorkorderCases.Where(x => x.Id == row.Id).ExecuteUpdateAsync(s =>
                    s.SetProperty(x => x.UpdatedAt, LegacySeed.Now).SetProperty(x => x.Description, "Fix the gate now"));
            }
        };

        var report = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(attempts, Is.EqualTo(new[] { 1, 2 }));
        Assert.That(report.Migrated, Is.EqualTo(1));
        Assert.That(report.Failed, Is.Zero);
        Assert.That((await db.AdhocTasks.AsNoTracking().SingleAsync()).Title, Is.EqualTo("Fix the gate now"),
            "the retry uses the fresh read");
    }

    [Test]
    public async Task FamilyThatKeepsChanging_FailsAfterThreeAttempts()
    {
        var db = BackendConfigurationPnDbContext!;
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        var sut = Sut();
        var attempts = 0;
        sut.BeforeWrite = async (_, attempt) =>
        {
            attempts = attempt;
            await using var other = CreateFreshBackendConfigurationDbContext();
            await other.WorkorderCases.Where(x => x.Id == row.Id).ExecuteUpdateAsync(s =>
                s.SetProperty(x => x.UpdatedAt, LegacySeed.Now.AddMinutes(-attempt)));
        };

        var report = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(attempts, Is.EqualTo(3));
        Assert.That(report.Failed, Is.EqualTo(1));
        Assert.That(report.FailedFamilyLegacyIds, Is.EqualTo(new[] { row.Id }));
        Assert.That(await db.AdhocTasks.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task TransientPhotoStorageError_FailsTheFamily_AndTheRerunMigratesIt()
    {
        var db = BackendConfigurationPnDbContext!;
        var photo = await LegacyPhotoAsync();
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        await LegacySeed.ImageAsync(db, row.Id, photo.Id);
        var flaky = new FlakyStorage(_storage);

        var first = await new AdhocLegacyMigrator(db, _sdk, flaky, new FixedClock(LegacySeed.Now))
            .RunAsync(false, CancellationToken.None);

        Assert.That(first.Failed, Is.EqualTo(1));
        Assert.That(first.Migrated, Is.Zero);
        Assert.That(await db.AdhocTasks.CountAsync(), Is.Zero);

        flaky.Break = false;
        var second = await new AdhocLegacyMigrator(db, _sdk, flaky, new FixedClock(LegacySeed.Now))
            .RunAsync(false, CancellationToken.None);
        Assert.That(second.Migrated, Is.EqualTo(1));
        Assert.That(second.PhotosCopied, Is.EqualTo(1));
    }

    private sealed class FlakyStorage(FakeAdhocPhotoStorage inner)
        : BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.IAdhocPhotoStorage
    {
        public bool Break { get; set; } = true;

        public Task PutAsync(string fileName, Stream content) =>
            Break ? throw new IOException("storage unavailable") : inner.PutAsync(fileName, content);

        public Task<Stream> GetAsync(string fileName) =>
            Break ? throw new IOException("storage unavailable") : inner.GetAsync(fileName);
    }

    [Test]
    public async Task SuccessfulRun_ReportsDoneWithNoFailures_AndDoesNotTouchTheFlag()
    {
        await SeedTwoFamiliesAsync();

        var report = await Sut().RunAsync(false, CancellationToken.None);

        Assert.That(report.State, Is.EqualTo(AdhocLegacyMigrationState.Done));
        Assert.That(report.Failed, Is.Zero);
        Assert.That(report.FinishedAt, Is.Not.Null);
        Assert.That(report.FailureReason, Is.Null);
        Assert.That(await BackendConfigurationPnDbContext!.PluginConfigurationValues
            .AnyAsync(x => x.Name.Contains("AdhocLegacyMigrated")), Is.False, "the worker sets the flag, not the migrator");
    }

    [Test]
    public async Task RunWithFailures_ReportsFailedFamilies()
    {
        var db = BackendConfigurationPnDbContext!;
        await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        var sut = Sut();
        sut.AfterWrite = _ => throw new InvalidOperationException("boom");

        var report = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(report.Failed, Is.EqualTo(1));
        Assert.That(report.State, Is.EqualTo(AdhocLegacyMigrationState.Done));
    }

    [Test]
    public async Task DuplicateLeadingRows_AreListedInTheReport()
    {
        var db = BackendConfigurationPnDbContext!;
        var group = Guid.NewGuid();
        var root = await LegacySeed.RowAsync(db, _pw, groupId: group, leading: false);
        await LegacySeed.RowAsync(db, _pw, groupId: group, parent: root);
        var second = await LegacySeed.RowAsync(db, _pw, groupId: group, parent: root);

        var report = await Sut().RunAsync(false, CancellationToken.None);

        Assert.That(report.DuplicateLeadingLegacyIds, Is.EqualTo(new[] { second.Id }));
    }

    [Test]
    public async Task UnresolvedAssignee_IsReportedByLegacyId()
    {
        var db = BackendConfigurationPnDbContext!;
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        row.LastAssignedToName = "Night Crew";
        await db.SaveChangesAsync();

        var report = await Sut().RunAsync(false, CancellationToken.None);

        Assert.That(report.AssigneesUnresolved, Is.EqualTo(1));
        Assert.That(report.UnresolvedAssigneeLegacyIds, Is.EqualTo(new[] { row.Id }));
        Assert.That(await db.AdhocTaskAssignments.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Report_HasNoNames()
    {
        var db = BackendConfigurationPnDbContext!;
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid(), description: "Secret Barn Job");
        row.LastAssignedToName = "Night Crew";
        row.CreatedByName = "Jane Doe";
        row.CreatedByText = "jane.doe@example.org";
        row.SelectedAreaName = "Hidden Meadow";
        await db.SaveChangesAsync();

        var report = await Sut().RunAsync(false, CancellationToken.None);
        var json = JsonSerializer.Serialize(report);

        foreach (var forbidden in new[]
                     { "Night Crew", "Jane Doe", "John Roe", "jane.doe@example.org", "Hidden Meadow", "Secret Barn Job" })
        {
            Assert.That(json, Does.Not.Contain(forbidden));
        }
    }

    [Test]
    public async Task NullGroupIdFamily_IsSkippedAndListed_ThenMigratedOnceAfterTheBackfill()
    {
        var db = BackendConfigurationPnDbContext!;
        var root = await LegacySeed.RowAsync(db, _pw, leading: false);
        var leading = await LegacySeed.RowAsync(db, _pw, parent: root);

        var first = await Sut().RunAsync(false, CancellationToken.None);

        Assert.That(first.PendingGroupId, Is.EqualTo(1));
        Assert.That(first.PendingGroupIdLegacyIds, Is.EqualTo(new[] { leading.Id }));
        Assert.That(first.Migrated, Is.Zero);
        Assert.That(await db.AdhocTasks.CountAsync(), Is.Zero);

        // The plugin backfill, simulated by hand: one GroupId on every row of the family.
        var group = Guid.NewGuid();
        await db.WorkorderCases.Where(x => x.Id == root.Id || x.Id == leading.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.GroupId, group));

        var second = await Sut().RunAsync(false, CancellationToken.None);
        Assert.That(second.Migrated, Is.EqualTo(1));
        Assert.That(second.PendingGroupId, Is.Zero);

        var third = await Sut().RunAsync(false, CancellationToken.None);
        Assert.That(third.Migrated, Is.Zero);
        Assert.That(third.SkippedExisting, Is.EqualTo(1));
        Assert.That(await db.AdhocTasks.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task InvalidPropertyWorker_IsSkippedAndListed()
    {
        var db = BackendConfigurationPnDbContext!;
        var other = await LegacySeed.WorkerAsync(db);
        var row = await LegacySeed.RowAsync(db, other.PropertyWorkerId, groupId: Guid.NewGuid());
        await db.PropertyWorkers.Where(x => x.Id == other.PropertyWorkerId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));

        var report = await Sut().RunAsync(false, CancellationToken.None);

        Assert.That(report.InvalidPropertyWorker, Is.EqualTo(1));
        Assert.That(report.InvalidPropertyWorkerLegacyIds, Is.EqualTo(new[] { row.Id }));
        Assert.That(await db.AdhocTasks.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Counts_AddUpToTheFamiliesInScope()
    {
        var db = BackendConfigurationPnDbContext!;
        await SeedTwoFamiliesAsync();
        await Sut().RunAsync(false, CancellationToken.None); // two skipped on the next pass
        await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid()); // migrated
        await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid()); // failed below
        await LegacySeed.RowAsync(db, _pw); // pending
        var bad = await LegacySeed.WorkerAsync(db);
        await LegacySeed.RowAsync(db, bad.PropertyWorkerId, groupId: Guid.NewGuid()); // invalid
        await db.PropertyWorkers.Where(x => x.Id == bad.PropertyWorkerId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
        var sut = Sut();
        var writes = 0;
        sut.AfterWrite = _ => ++writes == 2 ? throw new InvalidOperationException("boom") : Task.CompletedTask;

        var r = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(r.InScopeOpen + r.InScopeDone, Is.EqualTo(6));
        Assert.That(r.Migrated + r.SkippedExisting + r.Failed + r.PendingGroupId + r.InvalidPropertyWorker + r.LeftScope,
            Is.EqualTo(6));
        Assert.That((r.Migrated, r.SkippedExisting, r.Failed, r.PendingGroupId, r.InvalidPropertyWorker),
            Is.EqualTo((1, 2, 1, 1, 1)));
    }

    [Test]
    public async Task IntakeRowOfAnotherFamilyUnderTheLeadingRow_IsNotAChange()
    {
        var db = BackendConfigurationPnDbContext!;
        var group = Guid.NewGuid();
        var leading = await LegacySeed.RowAsync(db, _pw, groupId: group);
        await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.NewTask, Guid.NewGuid(), leading, leading: false, caseId: 0);
        var attempts = new List<int>();
        var sut = Sut();
        sut.BeforeWrite = (_, attempt) =>
        {
            attempts.Add(attempt);
            return Task.CompletedTask;
        };

        var report = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(attempts, Is.EqualTo(new[] { 1 }));
        Assert.That(report.Migrated, Is.EqualTo(1));
    }

    [Test]
    public async Task NewGenerationAppearingDuringTheRun_IsPickedUpByTheRetry()
    {
        var db = BackendConfigurationPnDbContext!;
        var group = Guid.NewGuid();
        var first = await LegacySeed.RowAsync(db, _pw, groupId: group, description: "Old text");
        var sut = Sut();
        sut.BeforeWrite = async (_, attempt) =>
        {
            if (attempt != 1)
            {
                return;
            }

            await using var other = CreateFreshBackendConfigurationDbContext();
            await other.WorkorderCases.Where(x => x.Id == first.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeadingCase, false));
            await LegacySeed.RowAsync(other, _pw, groupId: group, parent: first, description: "New text");
        };

        var report = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(report.Migrated, Is.EqualTo(1));
        Assert.That((await db.AdhocTasks.AsNoTracking().SingleAsync()).Title, Is.EqualTo("New text"));
    }

    [Test]
    public async Task FamilyThatLeftTheScopeDuringTheRun_IsCountedAndItsPhotoCopyListedAsOrphan()
    {
        var db = BackendConfigurationPnDbContext!;
        var photo = await LegacyPhotoAsync();
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        await LegacySeed.ImageAsync(db, row.Id, photo.Id);
        var sut = Sut();
        sut.BeforeWrite = async (_, attempt) =>
        {
            await using var other = CreateFreshBackendConfigurationDbContext();
            await other.WorkorderCases.Where(x => x.Id == row.Id).ExecuteUpdateAsync(s =>
                s.SetProperty(x => x.UpdatedAt, LegacySeed.Now).SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
        };

        var report = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(report.LeftScope, Is.EqualTo(1));
        Assert.That(report.Migrated, Is.Zero);
        Assert.That(report.OrphanPhotoUploadIds, Has.Count.EqualTo(1));
        Assert.That(await db.AdhocTasks.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task FailedFamily_ListsItsPhotoCopyAsOrphan()
    {
        var db = BackendConfigurationPnDbContext!;
        var photo = await LegacyPhotoAsync();
        var row = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        await LegacySeed.ImageAsync(db, row.Id, photo.Id);
        var sut = Sut();
        sut.AfterWrite = _ => throw new InvalidOperationException("boom");

        var report = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(report.Failed, Is.EqualTo(1));
        Assert.That(report.OrphanPhotoUploadIds, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task StorageTimeout_FailsOnlyThatFamily_NotThePass()
    {
        var db = BackendConfigurationPnDbContext!;
        var photo = await LegacyPhotoAsync();
        var slow = await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        await LegacySeed.ImageAsync(db, slow.Id, photo.Id);
        await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid());
        var timeout = new TimeoutStorage(_storage);

        var report = await new AdhocLegacyMigrator(db, _sdk, timeout, new FixedClock(LegacySeed.Now))
            .RunAsync(false, CancellationToken.None);

        Assert.That(report.State, Is.EqualTo(AdhocLegacyMigrationState.Done));
        Assert.That(report.Failed, Is.EqualTo(1));
        Assert.That(report.Migrated, Is.EqualTo(1));
    }

    [Test]
    public async Task CancelledToken_StopsThePass()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThatAsync(() => Sut().RunAsync(false, cts.Token), Throws.InstanceOf<OperationCanceledException>());
    }

    private sealed class TimeoutStorage(FakeAdhocPhotoStorage inner)
        : BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.IAdhocPhotoStorage
    {
        public Task PutAsync(string fileName, Stream content) => inner.PutAsync(fileName, content);

        public Task<Stream> GetAsync(string fileName) => throw new TaskCanceledException("request timed out");
    }
}
