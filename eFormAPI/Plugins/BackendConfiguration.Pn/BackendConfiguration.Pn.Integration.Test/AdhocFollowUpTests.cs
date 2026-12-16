#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Adhoc;
using AdhocEventType = Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocEventType;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Kpis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Phase 6, follow-up tasks from inspections: CreateFollowUp (system creator, Til fordeling, no deadline, idempotent on
/// the SourceRef, validation), "Snarest" first in the web tabs and the app list, never overdue, and the proto fields
/// source (39) and asap (40).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocFollowUpTests : TestBaseSetup
{
    // 2026-12-10 11:00 in Copenhagen.
    private static readonly DateTime Now = new(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);

    private int _property;
    private int _worker;
    private readonly List<BackendConfigurationPnDbContext> _freshContexts = [];

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetSettingAsync(db, AdhocTimeZone.SettingName, "Europe/Copenhagen");
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.LegacyMigratedName, "true");
        _worker = AdhocTestKit.NextSiteId();
        _property = await AdhocTestKit.PropertyWithAsync(db, _worker);
    }

    [TearDown]
    public async Task DisposeFreshContexts()
    {
        foreach (var db in _freshContexts)
        {
            await db.DisposeAsync();
        }

        _freshContexts.Clear();
    }

    private BackendConfigurationAdhocService Sut(BackendConfigurationPnDbContext? db = null,
        Microting.eFormApi.BasePn.Abstractions.IEFormCoreService? core = null) =>
        AdhocTestKit.CreateSut(db ?? BackendConfigurationPnDbContext!, core, clock: new FakeTimeProvider(Now));

    private AdhocFollowUpCreateModel FollowUp(string sourceRef = "inspection-17", string title = "Gelænder løst") =>
        new() { SourceRef = sourceRef, PropertyId = _property, Title = title, Description = "Fundet ved kontrol" };

    private Task<AdhocTaskModel> CreateAsync(AdhocFollowUpCreateModel? model = null) =>
        Sut().CreateFollowUp(model ?? FollowUp());

    /// <summary>A plain task written directly, so status, deadline and creation time are exactly what the test needs.</summary>
    private async Task<AdhocTaskEntity> SeedAsync(string title, AdhocTaskStatus status, DateOnly? deadline = null,
        bool urgent = false, AdhocTaskSource source = AdhocTaskSource.Web)
    {
        var row = new AdhocTaskEntity
        {
            Title = title, Description = "", PropertyId = _property, Status = status, Urgent = urgent,
            DeadlineDate = deadline, Source = source, CompletedAt = status == AdhocTaskStatus.Done ? Now : null,
        };
        AdhocTransitions.ApplyStatus(row, status);
        await row.Create(BackendConfigurationPnDbContext!);
        return row;
    }

    /// <summary>Changes the row behind the tracker, then clears it so the next request loads the row fresh.</summary>
    private async Task SetFollowUpAsync(int taskId, AdhocTaskStatus status, DateOnly? deadline = null)
    {
        await BackendConfigurationPnDbContext!.AdhocTasks.Where(t => t.Id == taskId).ExecuteUpdateAsync(s => s
            .SetProperty(t => t.Status, status)
            .SetProperty(t => t.Completed, status == AdhocTaskStatus.Done)
            .SetProperty(t => t.DeadlineDate, deadline));
        BackendConfigurationPnDbContext.ChangeTracker.Clear();
    }

    // ---- create ----

    [Test]
    public async Task Create_LandsInToDistribute_ByTheSystem_WithoutDeadline()
    {
        var task = await CreateAsync();

        Assert.That(task.Status, Is.EqualTo(AdhocTaskStatus.ToDistribute));
        Assert.That((task.Source, task.SourceRef), Is.EqualTo((AdhocTaskSource.Control, "inspection-17")));
        Assert.That((task.CreatedByKind, task.CreatedByName, task.CreatedByWorkerId),
            Is.EqualTo((AdhocActorKind.System, "Kontrol i AppM6", 0)));
        Assert.That((task.Title, task.Description, task.PropertyId),
            Is.EqualTo(("Gelænder løst", "Fundet ved kontrol", _property)));
        Assert.That((task.DeadlineDate, task.Deadline, task.DeadlineState), Is.EqualTo(((DateOnly?)null, (DateTime?)null, "none")));
        Assert.That(task.AssignedWorkerIds, Is.Empty);
        Assert.That(task.GroupIds, Is.Empty);
        Assert.That(task.Asap, Is.True);

        var events = await BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .Where(e => e.AdhocTaskId == task.Id).ToListAsync();
        Assert.That(events, Has.Count.EqualTo(1));
        Assert.That((events[0].Type, events[0].Channel, events[0].ActorKind, events[0].ActorName, events[0].ActorSiteId),
            Is.EqualTo((AdhocEventType.Created, AdhocChannel.System, AdhocActorKind.System, "Kontrol i AppM6", (int?)null)));
        Assert.That(await BackendConfigurationPnDbContext.AdhocNotifications.CountAsync(), Is.Zero,
            "a task without recipients notifies nobody");
    }

    [Test]
    public async Task Create_Repeat_ReturnsTheExistingTask_NeverASecondOne()
    {
        var first = await CreateAsync();

        var again = await CreateAsync(FollowUp(" inspection-17 ", "Another title"));

        Assert.That(again.Id, Is.EqualTo(first.Id));
        Assert.That(again.Title, Is.EqualTo("Gelænder løst"), "the repeat changes nothing");
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(), Is.EqualTo(1));
        Assert.That(await BackendConfigurationPnDbContext.AdhocTaskEvents.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task Create_Repeat_AfterADispatch_ReturnsTheTaskAsItIsNow()
    {
        var first = await CreateAsync();
        await new AdhocTaskAssignment { AdhocTaskId = first.Id, WorkerId = _worker }.Create(BackendConfigurationPnDbContext!);
        await SetFollowUpAsync(first.Id, AdhocTaskStatus.New);

        var again = await CreateAsync();

        Assert.That((again.Id, again.Status), Is.EqualTo((first.Id, AdhocTaskStatus.New)));
        Assert.That(again.AssignedWorkerIds, Is.EqualTo(new[] { _worker }));
    }

    [Test]
    public async Task Create_OtherSourceRef_IsAnotherTask_AndAnotherSourcesRefDoesNotCount()
    {
        var legacy = await SeedAsync("legacy", AdhocTaskStatus.New, source: AdhocTaskSource.Legacy);
        await BackendConfigurationPnDbContext!.AdhocTasks.Where(t => t.Id == legacy.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.SourceRef, "inspection-17"));
        BackendConfigurationPnDbContext.ChangeTracker.Clear();

        var a = await CreateAsync();
        var b = await CreateAsync(FollowUp("inspection-18"));

        Assert.That(new[] { a.Id, b.Id, legacy.Id }, Is.Unique);
    }

    [Test]
    public async Task Create_ConcurrentCallsWithTheSameSourceRef_MakeOneTask()
    {
        var calls = Enumerable.Range(0, 4).Select(_ =>
        {
            var db = CreateFreshBackendConfigurationDbContext();
            _freshContexts.Add(db);
            return Task.Run(() => Sut(db).CreateFollowUp(FollowUp()));
        }).ToList();

        var results = await Task.WhenAll(calls);

        Assert.That(results.Select(r => r.Id).Distinct().Count(), Is.EqualTo(1));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task Create_ADeletedFollowUp_IsNotRecreated()
    {
        var first = await CreateAsync();
        await Sut().Delete(AdhocTestKit.Owner(), first.Id);

        await Assert.ThrowsAsync<AdhocTaskNotFoundException>(() => CreateAsync());
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task Create_WithPhotos_StoresThemOnTheTask()
    {
        var core = await GetCore();
        var photos = new FakeAdhocPhotoStorage();
        var model = FollowUp();
        model.Photos =
        [
            new AdhocFollowUpPhotoModel { ContentType = "image/jpeg", Content = [0xFF, 0xD8, 0xFF, 1] },
            new AdhocFollowUpPhotoModel { ContentType = "image/png", Content = [0x89, 0x50, 0x4E, 2] },
        ];

        var task = await AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, AdhocTestKit.CoreHelperFor(core),
            photos, clock: new FakeTimeProvider(Now)).CreateFollowUp(model);

        Assert.That(task.Photos.Select(p => p.ContentType), Is.EquivalentTo(new[] { "image/jpeg", "image/png" }));
        Assert.That(photos.PutCount, Is.EqualTo(2));
    }

    private static IEnumerable<TestCaseData> InvalidFollowUps()
    {
        yield return new TestCaseData((Action<AdhocFollowUpCreateModel>)(m => m.SourceRef = "")).SetName("EmptySourceRef");
        yield return new TestCaseData((Action<AdhocFollowUpCreateModel>)(m => m.SourceRef = "   ")).SetName("BlankSourceRef");
        yield return new TestCaseData((Action<AdhocFollowUpCreateModel>)(m => m.SourceRef = new string('x', 65))).SetName("SourceRefTooLong");
        yield return new TestCaseData((Action<AdhocFollowUpCreateModel>)(m => m.Title = " ")).SetName("BlankTitle");
        yield return new TestCaseData((Action<AdhocFollowUpCreateModel>)(m => m.Title = new string('x', 251))).SetName("TitleTooLong");
        yield return new TestCaseData((Action<AdhocFollowUpCreateModel>)(m => m.PropertyId = int.MaxValue)).SetName("UnknownProperty");
        yield return new TestCaseData((Action<AdhocFollowUpCreateModel>)(m => m.Photos =
            [new AdhocFollowUpPhotoModel { ContentType = "image/jpeg", Content = [] }])).SetName("EmptyPhoto");
        yield return new TestCaseData((Action<AdhocFollowUpCreateModel>)(m => m.Photos =
            [new AdhocFollowUpPhotoModel { ContentType = "application/pdf", Content = [1, 2] }])).SetName("NotAnImage");
    }

    [TestCaseSource(nameof(InvalidFollowUps))]
    public async Task Create_InvalidInput_IsRefused_AndWritesNothing(Action<AdhocFollowUpCreateModel> spoil)
    {
        var model = FollowUp();
        spoil(model);

        await Assert.ThrowsAsync<ArgumentException>(() => CreateAsync(model));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Create_OnARemovedProperty_IsRefused()
    {
        await BackendConfigurationPnDbContext!.Properties.Where(p => p.Id == _property)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.WorkflowState, Constants.WorkflowStates.Removed));
        BackendConfigurationPnDbContext.ChangeTracker.Clear();

        await Assert.ThrowsAsync<ArgumentException>(() => CreateAsync());
    }

    [Test]
    public async Task Create_TheSourceRefColumnWidth_IsAccepted()
    {
        var task = await CreateAsync(FollowUp(new string('r', 64)));

        Assert.That(task.SourceRef, Has.Length.EqualTo(64));
    }

    // ---- Til fordeling, sorting ----

    [Test]
    public async Task Index_ToDistribute_CountsIt_AndSnarestSortsFirst()
    {
        await SeedAsync("overdue urgent", AdhocTaskStatus.ToDistribute, new DateOnly(2026, 12, 1), urgent: true);
        var followUp = await CreateAsync();
        await SeedAsync("newest", AdhocTaskStatus.ToDistribute);

        var result = await Sut().IndexTasks(AdhocTestKit.Owner(),
            new AdhocTaskFiltersModel { Tab = 3, PropertyId = _property });

        Assert.That(result.ToDistributeCount, Is.EqualTo(3));
        Assert.That(result.Entities.Select(e => e.Title), Is.EqualTo(new[] { "Gelænder løst", "overdue urgent", "newest" }));
        Assert.That(result.Entities.Select(e => e.Asap), Is.EqualTo(new[] { true, false, false }));
        Assert.That(result.Entities[0].Id, Is.EqualTo(followUp.Id));
    }

    [Test]
    public async Task Index_Open_DispatchedSnarestSortsFirst_UntilItGetsADeadline()
    {
        await SeedAsync("overdue urgent", AdhocTaskStatus.InProgress, new DateOnly(2026, 12, 1), urgent: true);
        var followUp = await CreateAsync();
        await SetFollowUpAsync(followUp.Id, AdhocTaskStatus.New);

        var open = await Sut().IndexTasks(AdhocTestKit.Owner(), new AdhocTaskFiltersModel { Tab = 0, PropertyId = _property });
        Assert.That(open.Entities.Select(e => e.Title), Is.EqualTo(new[] { "Gelænder løst", "overdue urgent" }));

        await SetFollowUpAsync(followUp.Id, AdhocTaskStatus.New, new DateOnly(2026, 12, 20));
        open = await Sut().IndexTasks(AdhocTestKit.Owner(), new AdhocTaskFiltersModel { Tab = 0, PropertyId = _property });
        Assert.That(open.Entities.Select(e => e.Title), Is.EqualTo(new[] { "overdue urgent", "Gelænder løst" }));
        Assert.That(open.Entities[1].Asap, Is.False, "a follow-up with a deadline is no longer Snarest");
    }

    [Test]
    public async Task ADoneFollowUp_IsNoLongerSnarest()
    {
        var followUp = await CreateAsync();
        await SetFollowUpAsync(followUp.Id, AdhocTaskStatus.Done);

        var task = await Sut().GetTask(AdhocTestKit.Owner(), followUp.Id);

        Assert.That((task.Asap, task.DeadlineState), Is.EqualTo((false, "done")));
    }

    // ---- never overdue ----

    [Test]
    public async Task Snarest_IsNeverOverdue_InTheChipOrTheKpis()
    {
        await SeedAsync("overdue", AdhocTaskStatus.New, new DateOnly(2026, 12, 1));
        var followUp = await CreateAsync();
        await SetFollowUpAsync(followUp.Id, AdhocTaskStatus.InProgress);

        var kpis = await new AdhocKpiService(BackendConfigurationPnDbContext!,
                new AdhocAccessResolver(BackendConfigurationPnDbContext!), new FakeTimeProvider(Now))
            .GetKpis(AdhocTestKit.Owner(), null, null, _property);
        var task = await Sut().GetTask(AdhocTestKit.Owner(), followUp.Id);

        Assert.That((kpis.Open, kpis.OverdueOpen), Is.EqualTo((2, 1)), "only the task with a passed deadline is overdue");
        Assert.That((task.DeadlineState, task.Asap), Is.EqualTo(("none", true)));
    }

    // ---- the app (gRPC ListTasks) ----

    [Test]
    public async Task Grpc_ListTasks_SnarestFirst_WithSourceAndAsap()
    {
        var followUp = await CreateAsync();
        await new AdhocTaskAssignment { AdhocTaskId = followUp.Id, WorkerId = _worker }.Create(BackendConfigurationPnDbContext!);
        await SetFollowUpAsync(followUp.Id, AdhocTaskStatus.New);
        var newer = await SeedAsync("newer", AdhocTaskStatus.New, source: AdhocTaskSource.App);
        await new AdhocTaskAssignment { AdhocTaskId = newer.Id, WorkerId = _worker }.Create(BackendConfigurationPnDbContext!);
        await BackendConfigurationPnDbContext!.AdhocTasks.Where(t => t.Id == newer.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.CreatedAt, DateTime.UtcNow.AddHours(1)));
        BackendConfigurationPnDbContext.ChangeTracker.Clear();

        var db = CreateFreshBackendConfigurationDbContext();
        _freshContexts.Add(db);
        var list = await AdhocTestKit.GrpcAs(db, BaseDbContext, _worker)
            .ListTasks(new ListTasksRequest(), new AdhocCallContext(AdhocTestKit.NewClientVersion));

        Assert.That(list.Tasks.Select(t => t.Title), Is.EqualTo(new[] { "Gelænder løst", "newer" }));
        Assert.That(list.Tasks.Select(t => (t.Source, t.Asap)), Is.EqualTo(new[] { (4, true), (1, false) }));
        Assert.That(list.Tasks[0].DeadlineDate, Is.Empty);
    }
}
