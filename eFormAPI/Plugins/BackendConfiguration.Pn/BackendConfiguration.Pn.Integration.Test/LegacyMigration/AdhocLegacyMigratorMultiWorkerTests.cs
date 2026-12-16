#nullable enable
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Integration.Test.LegacyMigration;

/// <summary>
/// The rehearsal's bug 1: legacy hangs one non-leading copy (real CaseId, same GroupId) per property worker under the
/// leading row. Those copies are there when the family is read and must not count as a C-10 change. Plus the dry
/// run predicting the run, and the per-family failure reason in the report.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocLegacyMigratorMultiWorkerTests : TestBaseSetup
{
    private sealed class FixedClock(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private int _pw;
    private int _propertyId;
    private int _siteId;
    private Microting.eForm.Infrastructure.MicrotingDbContext _sdk = null!;

    [TearDown]
    public async Task DisposeSdk() => await _sdk.DisposeAsync();

    [SetUp]
    public async Task Seed()
    {
        _sdk = (await GetCore()).DbContextHelper.GetDbContext();
        await LegacySeed.CleanLegacyAsync(BackendConfigurationPnDbContext!);
        await AdhocTestKit.CleanAdhocAsync(BackendConfigurationPnDbContext!);
        (_pw, _propertyId, _siteId) = await LegacySeed.WorkerAsync(BackendConfigurationPnDbContext!);
    }

    private AdhocLegacyMigrator Sut() =>
        new(BackendConfigurationPnDbContext!, _sdk, new FakeAdhocPhotoStorage(), new FixedClock(LegacySeed.Now));

    /// <summary>
    /// A web-created task on a property with three workers, as legacy CreateTask leaves it: the leading row (CaseId 0,
    /// assigned to the first worker) and one non-leading copy per other worker, each with its own case and site.
    /// </summary>
    private async Task<WorkorderCase> MultiWorkerFamilyAsync(
        string description = "Fix the gate")
    {
        var db = BackendConfigurationPnDbContext!;
        var group = Guid.NewGuid();
        var leading = await LegacySeed.RowAsync(db, _pw, groupId: group, caseId: 0, description: description);
        leading.AssignedToSdkSiteId = _siteId;
        leading.LastAssignedToName = "Worker A";
        await db.SaveChangesAsync();

        for (var i = 0; i < 2; i++)
        {
            var other = await LegacySeed.WorkerAsync(db, _propertyId);
            var copy = await LegacySeed.RowAsync(db, other.PropertyWorkerId, groupId: group, parent: leading,
                leading: false, caseId: 123 + i, description: description);
            copy.AssignedToSdkSiteId = other.SiteId;
            copy.LastAssignedToName = $"Worker {(char)('B' + i)}";
            await db.SaveChangesAsync();
        }

        return leading;
    }

    /// <summary>A BeforeWrite hook that touches the leading row on every attempt, so the family never settles.</summary>
    private Func<LegacyFamily, int, Task> TouchLeadingEveryAttempt(int leadingId, Action<int>? onAttempt = null) =>
        async (_, attempt) =>
        {
            onAttempt?.Invoke(attempt);
            await using var other = CreateFreshBackendConfigurationDbContext();
            await other.WorkorderCases.Where(x => x.Id == leadingId).ExecuteUpdateAsync(s =>
                s.SetProperty(x => x.UpdatedAt, LegacySeed.Now.AddMinutes(-attempt)));
        };

    [Test]
    public async Task MultiWorkerFamily_MigratesInOneAttempt_WithTheLegacyAssigneeOnce()
    {
        var leading = await MultiWorkerFamilyAsync();
        var attempts = new List<int>();
        var sut = Sut();
        sut.BeforeWrite = (_, attempt) =>
        {
            attempts.Add(attempt);
            return Task.CompletedTask;
        };

        var report = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(attempts, Is.EqualTo(new[] { 1 }), "the copies under the leading row are not a change");
        Assert.That(report.Migrated, Is.EqualTo(1));
        Assert.That(report.Failed, Is.Zero);
        Assert.That(report.FailedFamilies, Is.Empty);
        var db = BackendConfigurationPnDbContext!;
        var task = await db.AdhocTasks.AsNoTracking().SingleAsync();
        Assert.That(task.SourceRef, Is.EqualTo(leading.GroupId.ToString()));
        // The copies are the legacy fan-out to every worker's device ("Assigned to: A" on the others), not assignees.
        Assert.That(await db.AdhocTaskAssignments.Where(a => a.AdhocTaskId == task.Id).Select(a => a.WorkerId)
            .ToListAsync(), Is.EqualTo(new[] { _siteId }));
    }

    [Test]
    public async Task MultiWorkerFamily_NewGenerationAfterTheRead_IsRetriedWithTheFreshRead()
    {
        var leading = await MultiWorkerFamilyAsync("Old text");
        var attempts = new List<int>();
        var sut = Sut();
        sut.BeforeWrite = async (_, attempt) =>
        {
            attempts.Add(attempt);
            if (attempt != 1)
            {
                return;
            }

            // A web edit: the old leading row hands over to a new generation under it (its UpdatedAt untouched).
            await using var other = CreateFreshBackendConfigurationDbContext();
            await other.WorkorderCases.Where(x => x.Id == leading.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeadingCase, false));
            await LegacySeed.RowAsync(other, _pw, groupId: leading.GroupId, parent: leading, caseId: 200,
                description: "New text");
        };

        var report = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(attempts, Is.EqualTo(new[] { 1, 2 }));
        Assert.That(report.Migrated, Is.EqualTo(1));
        Assert.That(report.Failed, Is.Zero);
        Assert.That((await BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync()).Title,
            Is.EqualTo("New text"));
    }

    [Test]
    public async Task MultiWorkerFamily_ThatKeepsChanging_FailsWithTheChangedReason()
    {
        var leading = await MultiWorkerFamilyAsync();
        var sut = Sut();
        sut.BeforeWrite = TouchLeadingEveryAttempt(leading.Id);

        var report = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(report.Failed, Is.EqualTo(1));
        Assert.That(report.FailedFamilyLegacyIds, Is.EqualTo(new[] { leading.Id }));
        Assert.That(report.FailedFamilies, Is.EqualTo(new[]
        {
            new AdhocLegacyFamilyFailure(leading.Id, AdhocLegacyFamilyFailure.ChangedDuringMigration),
        }));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task DryRun_PredictsTheRun_ForAMixedSeed()
    {
        var db = BackendConfigurationPnDbContext!;
        await MultiWorkerFamilyAsync();
        await MultiWorkerFamilyAsync("Paint the door");
        (await LegacySeed.RowAsync(db, _pw, groupId: Guid.NewGuid())).SelectedAreaName = "Yard";
        (await LegacySeed.RowAsync(db, _pw, CaseStatusesEnum.Completed, Guid.NewGuid())).SelectedAreaName = "yard";
        await db.SaveChangesAsync();
        await LegacySeed.RowAsync(db, _pw); // pending GroupId
        var bad = await LegacySeed.WorkerAsync(db);
        await LegacySeed.RowAsync(db, bad.PropertyWorkerId, groupId: Guid.NewGuid()); // invalid property worker
        await db.PropertyWorkers.Where(x => x.Id == bad.PropertyWorkerId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));

        var dry = await Sut().RunAsync(true, CancellationToken.None);
        Assert.That(await db.AdhocTasks.CountAsync(), Is.Zero, "the dry run writes nothing");
        var run = await Sut().RunAsync(false, CancellationToken.None);

        Assert.That(dry.Migrated, Is.EqualTo(4));
        Assert.That(run.Migrated, Is.EqualTo(dry.Migrated));
        Assert.That(run.Failed, Is.EqualTo(dry.Failed).And.Zero);
        Assert.That(run.AreasCreated, Is.EqualTo(dry.AreasCreated).And.EqualTo(1));
        Assert.That((run.PendingGroupId, run.InvalidPropertyWorker),
            Is.EqualTo((dry.PendingGroupId, dry.InvalidPropertyWorker)).And.EqualTo((1, 1)));
        Assert.That(await db.AdhocTasks.CountAsync(), Is.EqualTo(run.Migrated));
    }

    [Test]
    public async Task DryRun_AppliesTheChangeCheck_LikeTheRun()
    {
        var leading = await MultiWorkerFamilyAsync();
        var sut = Sut();
        var lastAttempt = 0;
        sut.BeforeWrite = TouchLeadingEveryAttempt(leading.Id, attempt => lastAttempt = attempt);

        var dry = await sut.RunAsync(true, CancellationToken.None);

        Assert.That(lastAttempt, Is.EqualTo(AdhocLegacyMigrator.MaxAttempts));
        Assert.That(dry.Migrated, Is.Zero);
        Assert.That(dry.Failed, Is.EqualTo(1));
        Assert.That(dry.FailedFamilies.Single().Reason, Is.EqualTo(AdhocLegacyFamilyFailure.ChangedDuringMigration));
    }

    [Test]
    public async Task WriteError_IsReportedWithTypeAndMessage_InTheStoredJson()
    {
        var row = await LegacySeed.RowAsync(BackendConfigurationPnDbContext!, _pw, groupId: Guid.NewGuid());
        var sut = Sut();
        sut.AfterWrite = _ => throw new InvalidOperationException("boom");

        var report = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(report.FailedFamilies, Is.EqualTo(new[]
        {
            new AdhocLegacyFamilyFailure(row.Id, "InvalidOperationException: boom"),
        }));
        var json = AdhocLegacyMigrationReportJson.Serialize(report);
        Assert.That(json, Does.Contain($"\"failedFamilies\":[{{\"legacyId\":{row.Id},\"reason\":\"InvalidOperationException: boom\"}}]"));
        Assert.That(AdhocLegacyMigrationReportJson.TryDeserialize(json)!.FailedFamilies,
            Is.EqualTo(report.FailedFamilies));
    }

    [Test]
    public async Task ErrorMessage_HasItsQuotedValuesBlanked()
    {
        var row = await LegacySeed.RowAsync(BackendConfigurationPnDbContext!, _pw, groupId: Guid.NewGuid());
        var sut = Sut();
        sut.AfterWrite = _ => throw new InvalidOperationException(
            "Duplicate entry 'jane.doe@example.org' for key \"IX_Name\" in `Jane Doe`");

        var report = await sut.RunAsync(false, CancellationToken.None);

        Assert.That(report.FailedFamilies, Is.EqualTo(new[]
        {
            new AdhocLegacyFamilyFailure(row.Id, "InvalidOperationException: Duplicate entry '…' for key '…' in '…'"),
        }));
    }

    [Test]
    public async Task LongErrorMessage_IsCutInTheReport()
    {
        await LegacySeed.RowAsync(BackendConfigurationPnDbContext!, _pw, groupId: Guid.NewGuid());
        var sut = Sut();
        sut.AfterWrite = _ => throw new InvalidOperationException(new string('x', 1000));

        var report = await sut.RunAsync(false, CancellationToken.None);

        var reason = report.FailedFamilies.Single().Reason;
        Assert.That(reason, Has.Length.EqualTo(AdhocLegacyFamilyFailure.MaxReasonLength));
        Assert.That(reason, Does.StartWith("InvalidOperationException: xxx"));
    }
}
