using BackendConfiguration.Pn.Grpc.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using Microsoft.AspNetCore.Http;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using AdhocTagEntity = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.AdhocTag;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Old-client behaviour of <see cref="AdhocGrpcService"/> (#1566): every RPC the shipped
/// flutter-adhoc app calls, sent the way that app builds the request today
/// (lib/features/tasks/data/grpc/adhoc_grpc_api.dart + adhoc_wire_mapper.dart, which only
/// know the frozen v1 fields — see TestData/adhoc.v1.frozen.proto in the unit test project),
/// through the real service and database, asserting today's response. Later server work
/// (new fields, teams, groups) must keep these green: an installed app never sends the new
/// fields, so their absence has to keep meaning what it means today.
///
/// Pinned elsewhere, not repeated here: wire&lt;-&gt;model mapping and the RPC status-code
/// table with a faked service (Pn.Test AdhocGrpcServiceMappingTests, incl. Unauthenticated
/// for an unresolvable caller); the visibility/scope matrix (AdhocServiceVisibilityTests);
/// assignment/tag reconcile details (AdhocServiceTaskCrudTests); photo storage edge cases
/// (AdhocServicePhotoTests); reference-data filtering such as resigned workers
/// (AdhocServiceReferenceDataTests). GetTask is not called by the app and is left to those.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocGrpcOldClientTests : TestBaseSetup
{
    // SDK site ids no seeded PropertyWorker row uses, so seeded properties stay out of view.
    private const int Creator = 70007;
    private const int Assignee = 70009;
    private const int Outsider = 70011;

    /// <summary>One blob store per test: an upload and its download are separate RPC calls.</summary>
    private FakeAdhocPhotoStorage _photoStorage = new();

    [SetUp]
    public async Task CleanAdhocTables()
    {
        // FK-safe order; the Adhoc* tables are in no seed file and would accumulate.
        _photoStorage = new FakeAdhocPhotoStorage();
        var db = BackendConfigurationPnDbContext!;
        db.AdhocTaskTags.RemoveRange(db.AdhocTaskTags);
        db.AdhocTaskAssignments.RemoveRange(db.AdhocTaskAssignments);
        db.AdhocTaskAssignmentLogs.RemoveRange(db.AdhocTaskAssignmentLogs);
        db.AdhocTaskComments.RemoveRange(db.AdhocTaskComments);
        db.AdhocTaskPhotos.RemoveRange(db.AdhocTaskPhotos);
        await db.SaveChangesAsync();
        db.AdhocTasks.RemoveRange(db.AdhocTasks);
        db.AdhocTags.RemoveRange(db.AdhocTags);
        db.AdhocAreas.RemoveRange(db.AdhocAreas);
        await db.SaveChangesAsync();
    }

    // ---------------------------------------------------------------------
    // Fixture helpers
    // ---------------------------------------------------------------------

    /// <summary>The service as seen by the app signed in as SDK site <paramref name="siteId"/>.</summary>
    private AdhocGrpcService As(int siteId, Microting.eForm.Infrastructure.Data.Entities.Site? site = null, eFormCore.Core? core = null)
    {
        var coreHelper = Substitute.For<IEFormCoreService>();
        if (core != null)
        {
            coreHelper.GetCore().Returns(Task.FromResult(core));
        }

        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(siteId);
        resolver.GetDisplayNameAsync(siteId).Returns(site?.Name ?? $"Worker {siteId}");

        var adhocService = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, coreHelper, _photoStorage);
        var actorResolver = new AdhocActorResolver(Substitute.For<IUserService>(), coreHelper, resolver, BaseDbContext,
            Substitute.For<IHttpContextAccessor>(), NullLogger<AdhocActorResolver>.Instance, BackendConfigurationPnDbContext!);
        return new AdhocGrpcService(adhocService, actorResolver,
            new AdhocAccessResolver(BackendConfigurationPnDbContext!),
            AdhocTestKit.LiveSyncGate(BackendConfigurationPnDbContext!), NullLogger<AdhocGrpcService>.Instance);
    }

    private static ServerCallContext Ctx() => Substitute.For<ServerCallContext>();

    private async Task<Property> CreatePropertyAsync(string name, params int[] siteIds)
    {
        var property = new Property
        {
            Name = name,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
        };
        await BackendConfigurationPnDbContext!.Properties.AddAsync(property);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        foreach (var siteId in siteIds)
        {
            await BackendConfigurationPnDbContext.PropertyWorkers.AddAsync(new PropertyWorker
            {
                PropertyId = property.Id,
                WorkerId = siteId,
                WorkflowState = Constants.WorkflowStates.Created,
                CreatedByUserId = 1,
                UpdatedByUserId = 1,
            });
        }
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        return property;
    }

    /// <summary>
    /// What createTaskRequestFromDraft sends: every draft field written, area_id "" for none,
    /// photo_ids always empty (photos upload after the create lands), timestamps unset for null.
    /// </summary>
    private static CreateTaskRequest AppCreateRequest(
        int propertyId,
        string title = "Leaking tap",
        ExecutionRule rule = ExecutionRule.AssignedOnly,
        IEnumerable<int>? assigned = null,
        IEnumerable<int>? tagIds = null,
        Timestamp? deadline = null)
    {
        var request = new CreateTaskRequest
        {
            Title = title,
            Description = "Kitchen, under the sink",
            Urgent = false,
            PropertyId = propertyId.ToString(),
            AreaId = "",
            VisibleReminder = false,
            DeadlineReminder = false,
            DeadlineReminderRepeat = ReminderRepeat.None,
            VisibleReminderMinutes = 480,
            DeadlineReminderMinutes = 480,
            ExecutionRule = rule,
        };
        if (deadline != null) request.Deadline = deadline;
        request.TagIds.AddRange((tagIds ?? []).Select(id => id.ToString()));
        request.AssignedWorkerIds.AddRange((assigned ?? []).Select(id => id.ToString()));
        return request;
    }

    /// <summary>What updateTaskRequestFromTask sends: the cached task, every editable field.</summary>
    private static UpdateTaskRequest AppUpdateRequest(AdhocTask task)
    {
        var request = new UpdateTaskRequest
        {
            Id = task.Id,
            Title = task.Title,
            Description = task.Description,
            Urgent = task.Urgent,
            PropertyId = task.PropertyId,
            AreaId = task.AreaId,
            VisibleReminder = task.VisibleReminder,
            DeadlineReminder = task.DeadlineReminder,
            DeadlineReminderRepeat = task.DeadlineReminderRepeat,
            VisibleReminderMinutes = task.VisibleReminderMinutes,
            DeadlineReminderMinutes = task.DeadlineReminderMinutes,
            ExecutionRule = task.ExecutionRule,
        };
        if (task.VisibleFrom != null) request.VisibleFrom = task.VisibleFrom;
        if (task.Deadline != null) request.Deadline = task.Deadline;
        request.TagIds.AddRange(task.TagIds);
        request.PhotoIds.AddRange(task.Photos.Select(p => p.Id));
        request.AssignedWorkerIds.AddRange(task.AssignedWorkerIds);
        return request;
    }

    private async Task<AdhocTask> CreateAsync(int siteId, CreateTaskRequest request) =>
        (await As(siteId).CreateTask(request, Ctx())).Task;

    private async Task<List<AdhocTask>> ListAsync(int siteId) =>
        (await As(siteId).ListTasks(new ListTasksRequest { Scope = TaskScope.Unspecified, PropertyId = "" }, Ctx()))
        .Tasks.ToList();

    /// <summary>Creator's task, assigned to Assignee, on a property both may see.</summary>
    private async Task<AdhocTask> SeedAssignedTaskAsync()
    {
        var property = await CreatePropertyAsync("Farm A", Creator, Assignee);
        return await CreateAsync(Creator, AppCreateRequest(property.Id, assigned: [Assignee]));
    }

    private async Task<AdhocTask> CompleteAsync(int siteId, string taskId, bool completed = true) =>
        (await As(siteId).SetCompleted(new SetCompletedRequest { TaskId = taskId, Completed = completed }, Ctx())).Task;

    private async Task<AdhocTask> ArchiveAsync(int siteId, string taskId) =>
        (await As(siteId).Archive(new ArchiveRequest { TaskId = taskId }, Ctx())).Task;

    private static async Task<StatusCode> StatusOf(Func<Task> call) =>
        (await Assert.ThrowsAsync<RpcException>(async () => await call()))!.StatusCode;

    // ---------------------------------------------------------------------
    // Identity
    // ---------------------------------------------------------------------

    [Test]
    public async Task GetCurrentWorker_EmptyRequest_ReturnsSiteIdNameAndAccessibleProperties()
    {
        var mine = await CreatePropertyAsync("Farm A", Creator);
        var theirs = await CreatePropertyAsync("Farm B", Outsider);

        var response = await As(Creator).GetCurrentWorker(new GetCurrentWorkerRequest(), Ctx());

        // Properties and PropertyWorkers accumulate across this fixture's tests, so only
        // this test's two properties are asserted on.
        Assert.That(response.WorkerId, Is.EqualTo(Creator.ToString()));
        Assert.That(response.DisplayName, Is.EqualTo($"Worker {Creator}"));
        Assert.That(response.PropertyIds, Does.Contain(mine.Id.ToString()));
        Assert.That(response.PropertyIds, Does.Not.Contain(theirs.Id.ToString()));
    }

    // ---------------------------------------------------------------------
    // Tasks
    // ---------------------------------------------------------------------

    [Test]
    public async Task CreateTask_AppDraft_EchoesEveryDraftField_AndStampsServerFields()
    {
        var property = await CreatePropertyAsync("Farm A", Creator, Assignee);
        var tag = new AdhocTagEntity { Name = "Plumbing" };
        await tag.Create(BackendConfigurationPnDbContext!);
        var deadline = Timestamp.FromDateTime(new DateTime(2027, 1, 15, 14, 30, 0, DateTimeKind.Utc));
        var request = AppCreateRequest(property.Id, rule: ExecutionRule.Everyone, assigned: [Assignee], tagIds: [tag.Id], deadline: deadline);
        request.Urgent = true;
        request.DeadlineReminder = true;
        request.DeadlineReminderRepeat = ReminderRepeat.Weekdays;
        request.DeadlineReminderMinutes = 600;

        var task = await CreateAsync(Creator, request);

        Assert.That(int.TryParse(task.Id, out _), Is.True, $"id '{task.Id}' is a decimal string");
        Assert.That(task.CreatedBy, Is.EqualTo(Creator.ToString()));
        Assert.That(task.CreatedAt, Is.Not.Null);
        Assert.That(
            (task.Title, task.Description, task.Urgent, task.PropertyId, task.AreaId),
            Is.EqualTo(("Leaking tap", "Kitchen, under the sink", true, property.Id.ToString(), "")));
        Assert.That(task.TagIds, Is.EqualTo(new[] { tag.Id.ToString() }));
        Assert.That(task.Photos, Is.Empty);
        Assert.That(task.VisibleFrom, Is.Null, "unset visible_from stays unset");
        Assert.That(task.Deadline, Is.EqualTo(deadline));
        Assert.That(
            (task.VisibleReminder, task.DeadlineReminder, task.DeadlineReminderRepeat, task.VisibleReminderMinutes, task.DeadlineReminderMinutes),
            Is.EqualTo((false, true, ReminderRepeat.Weekdays, 480, 600)));
        Assert.That(task.ExecutionRule, Is.EqualTo(ExecutionRule.Everyone));
        Assert.That(task.AssignedWorkerIds, Is.EqualTo(new[] { Assignee.ToString() }));
        var log = task.AssignmentLog.Single();
        Assert.That((log.ChangedBy, log.FromWorkerIds.Count, log.ToWorkerIds.Single()),
            Is.EqualTo((Creator.ToString(), 0, Assignee.ToString())));
        Assert.That((task.Completed, task.CompletedBy, task.CompletedAt), Is.EqualTo((false, "", (Timestamp?)null)));
        Assert.That((task.Archived, task.ArchivedAt), Is.EqualTo((false, (Timestamp?)null)));
        Assert.That(task.Comments, Is.Empty);
    }

    [Test]
    public async Task CreateTask_WithoutPropertyAccess_IsPermissionDenied()
    {
        var property = await CreatePropertyAsync("Farm B", Outsider);

        Assert.That(await StatusOf(() => CreateAsync(Creator, AppCreateRequest(property.Id))),
            Is.EqualTo(StatusCode.PermissionDenied));
    }

    /// <summary>
    /// The app always asks for scope UNSPECIFIED and property "" and filters locally, so the
    /// server must keep returning the caller's whole visible set — completed and archived too.
    /// </summary>
    [Test]
    public async Task ListTasks_UnspecifiedScope_ReturnsTheWholeVisibleSet_IncludingCompletedAndArchived()
    {
        var property = await CreatePropertyAsync("Farm A", Creator, Assignee, Outsider);
        var open = await CreateAsync(Creator, AppCreateRequest(property.Id, "open", assigned: [Assignee]));
        var completed = await CreateAsync(Creator, AppCreateRequest(property.Id, "completed"));
        await CompleteAsync(Creator, completed.Id);
        var archived = await CreateAsync(Creator, AppCreateRequest(property.Id, "archived"));
        await ArchiveAsync(Creator, archived.Id);
        var everyone = await CreateAsync(Outsider, AppCreateRequest(property.Id, "everyone", rule: ExecutionRule.Everyone));
        var hidden = await CreateAsync(Outsider, AppCreateRequest(property.Id, "outsider only", assigned: [Outsider]));

        var creatorSees = (await ListAsync(Creator)).Select(t => t.Title);
        var assigneeSees = (await ListAsync(Assignee)).Select(t => t.Title);

        Assert.That(creatorSees, Is.EquivalentTo(new[] { open.Title, completed.Title, archived.Title, everyone.Title }));
        Assert.That(assigneeSees, Is.EquivalentTo(new[] { open.Title, everyone.Title }));
        Assert.That(creatorSees, Does.Not.Contain(hidden.Title));
    }

    [Test]
    public async Task ListTasks_ListedTask_HasTheSameShapeAsTheCreateResponse()
    {
        var created = await SeedAssignedTaskAsync();

        var listed = (await ListAsync(Creator)).Single();

        Assert.That(listed, Is.EqualTo(created));
    }

    [Test]
    public async Task UpdateTask_ByCreator_ReplacesEveryEditableField_AndLogsTheAssignmentChange()
    {
        var property = await CreatePropertyAsync("Farm A", Creator, Assignee, Outsider);
        var area = new AdhocArea { PropertyId = property.Id, Name = "Barn" };
        await area.Create(BackendConfigurationPnDbContext!);
        var created = await CreateAsync(Creator, AppCreateRequest(property.Id, assigned: [Assignee]));

        var request = AppUpdateRequest(created);
        request.Title = "Leaking tap, hall";
        request.AreaId = area.Id.ToString();
        request.Urgent = true;
        request.VisibleFrom = Timestamp.FromDateTime(new DateTime(2027, 2, 1, 6, 0, 0, DateTimeKind.Utc));
        request.AssignedWorkerIds.Clear();
        request.AssignedWorkerIds.Add(Outsider.ToString());

        var updated = (await As(Creator).UpdateTask(request, Ctx())).Task;

        Assert.That(updated.Id, Is.EqualTo(created.Id));
        Assert.That((updated.Title, updated.AreaId, updated.Urgent), Is.EqualTo(("Leaking tap, hall", area.Id.ToString(), true)));
        Assert.That(updated.VisibleFrom, Is.EqualTo(request.VisibleFrom));
        Assert.That(updated.AssignedWorkerIds, Is.EqualTo(new[] { Outsider.ToString() }));
        Assert.That(updated.AssignmentLog, Has.Count.EqualTo(2));
        Assert.That(updated.AssignmentLog.Last().ToWorkerIds, Is.EqualTo(new[] { Outsider.ToString() }));
    }

    /// <summary>
    /// An assignee's app sends UpdateTask too (photo-only save). PermissionDenied would park the
    /// app's outbox row for good, so it must stay accepted and change nothing.
    /// </summary>
    [Test]
    public async Task UpdateTask_ByAssignee_IsAcceptedAndChangesNothing()
    {
        var created = await SeedAssignedTaskAsync();
        var request = AppUpdateRequest(created);
        request.Title = "assignee edit";

        var response = (await As(Assignee).UpdateTask(request, Ctx())).Task;

        Assert.That(response, Is.EqualTo(created));
        Assert.That((await ListAsync(Creator)).Single().Title, Is.EqualTo(created.Title));
    }

    [Test]
    public async Task SetCompleted_ByAssignee_StampsThePerformer_AndUncompleteClearsIt()
    {
        var created = await SeedAssignedTaskAsync();

        var done = await CompleteAsync(Assignee, created.Id);
        var undone = await CompleteAsync(Assignee, created.Id, completed: false);

        Assert.That((done.Completed, done.CompletedBy, done.CompletedAt != null), Is.EqualTo((true, Assignee.ToString(), true)));
        Assert.That((undone.Completed, undone.CompletedBy, undone.CompletedAt), Is.EqualTo((false, "", (Timestamp?)null)));
    }

    [Test]
    public async Task ArchiveThenReopen_ByCreator_RoundTripsArchivedAndClearsCompletion()
    {
        var property = await CreatePropertyAsync("Farm A", Creator);
        var created = await CreateAsync(Creator, AppCreateRequest(property.Id));
        await CompleteAsync(Creator, created.Id);

        var archived = await ArchiveAsync(Creator, created.Id);
        var reopened = (await As(Creator).Reopen(new ReopenRequest { TaskId = created.Id }, Ctx())).Task;

        Assert.That((archived.Archived, archived.ArchivedAt != null, archived.Completed), Is.EqualTo((true, true, true)));
        Assert.That((reopened.Archived, reopened.ArchivedAt, reopened.Completed, reopened.CompletedBy, reopened.CompletedAt),
            Is.EqualTo((false, (Timestamp?)null, false, "", (Timestamp?)null)));
    }

    [Test]
    public async Task ArchiveReopenDelete_ByNonCreator_ArePermissionDenied()
    {
        var created = await SeedAssignedTaskAsync();
        var assignee = As(Assignee);

        Assert.That(await StatusOf(() => assignee.Archive(new ArchiveRequest { TaskId = created.Id }, Ctx())), Is.EqualTo(StatusCode.PermissionDenied));
        Assert.That(await StatusOf(() => assignee.Reopen(new ReopenRequest { TaskId = created.Id }, Ctx())), Is.EqualTo(StatusCode.PermissionDenied));
        Assert.That(await StatusOf(() => assignee.Delete(new DeleteRequest { TaskId = created.Id }, Ctx())), Is.EqualTo(StatusCode.PermissionDenied));
    }

    /// <summary>The app's outbox treats NOT_FOUND on Delete as success, so a repeat must stay NOT_FOUND.</summary>
    [Test]
    public async Task Delete_ByCreator_RemovesTheTask_AndARepeatIsNotFound()
    {
        var property = await CreatePropertyAsync("Farm A", Creator);
        var created = await CreateAsync(Creator, AppCreateRequest(property.Id));

        var response = await As(Creator).Delete(new DeleteRequest { TaskId = created.Id }, Ctx());

        Assert.That(response, Is.EqualTo(new DeleteResponse()));
        Assert.That(await ListAsync(Creator), Is.Empty);
        Assert.That(await StatusOf(() => As(Creator).Delete(new DeleteRequest { TaskId = created.Id }, Ctx())),
            Is.EqualTo(StatusCode.NotFound));
    }

    [Test]
    public async Task AddComment_ByAssignee_AppendsAuthorTextAndTime()
    {
        var created = await SeedAssignedTaskAsync();

        var task = (await As(Assignee).AddComment(new AddCommentRequest { TaskId = created.Id, Text = "On it, æøå" }, Ctx())).Task;

        var comment = task.Comments.Single();
        Assert.That((comment.AuthorId, comment.Text, comment.CreatedAt != null), Is.EqualTo((Assignee.ToString(), "On it, æøå", true)));
    }

    // ---------------------------------------------------------------------
    // Photos
    // ---------------------------------------------------------------------

    /// <summary>
    /// The app's stream: one meta (task_id, content_type), then raw chunks; download consumes
    /// the leading meta and concatenates the chunks. Intended change in #1573 (decision G5): the creator's old app
    /// saving a keep-set without the assignee's photo (it has not synced it yet) no longer removes it - an omitting
    /// update removes only the caller's own and legacy photos (see the next test).
    /// </summary>
    [Test]
    public async Task UploadPhoto_ThenGetPhoto_RoundTripsTheBytes_AndTheAssigneesPhotoSurvivesTheCreatorsOmittingUpdate()
    {
        var property = await CreatePropertyAsync("Farm A", Creator, Assignee);
        var core = await GetCore();
        var creatorApp = As(Creator, core: core);
        var created = (await creatorApp.CreateTask(AppCreateRequest(property.Id, assigned: [Assignee]), Ctx())).Task;
        var bytes = Enumerable.Range(0, 100_000).Select(i => (byte)(i % 251)).ToArray();
        var upload = new List<UploadPhotoChunk>
        {
            new() { Meta = new UploadPhotoMeta { TaskId = created.Id, ContentType = "image/jpeg" } },
            new() { Chunk = ByteString.CopyFrom(bytes, 0, 65_536) },
            new() { Chunk = ByteString.CopyFrom(bytes, 65_536, bytes.Length - 65_536) },
        };

        var uploaded = await As(Assignee, core: core).UploadPhoto(new ChunkReader(upload), Ctx());
        var writer = new ChunkWriter();
        await As(Assignee, core: core).GetPhoto(new GetPhotoRequest { PhotoId = uploaded.PhotoId }, writer, Ctx());
        var listed = (await ListAsync(Creator)).Single();

        Assert.That(int.TryParse(uploaded.PhotoId, out _), Is.True, $"photo_id '{uploaded.PhotoId}' is a decimal string");
        Assert.That(writer.Written[0].KindCase, Is.EqualTo(PhotoChunk.KindOneofCase.Meta));
        Assert.That(writer.Written[0].Meta.ContentType, Is.EqualTo("image/jpeg"));
        Assert.That(writer.Written.Skip(1).Select(c => c.KindCase), Has.All.EqualTo(PhotoChunk.KindOneofCase.Chunk));
        Assert.That(writer.Written.Skip(1).SelectMany(c => c.Chunk.ToByteArray()).ToArray(), Is.EqualTo(bytes));
        Assert.That(listed.Photos.Select(p => (p.Id, p.ContentType)), Is.EqualTo(new[] { (uploaded.PhotoId, "image/jpeg") }));

        var request = AppUpdateRequest(listed);
        request.PhotoIds.Clear();
        var updated = (await creatorApp.UpdateTask(request, Ctx())).Task;

        Assert.That(updated.Photos.Select(p => p.Id), Is.EqualTo(new[] { uploaded.PhotoId }),
            "the assignee's photo survives the creator's omitting update");
    }

    /// <summary>The creator's own photo is still removed when its old app saves a keep-set without it.</summary>
    [Test]
    public async Task UpdateTask_OmittingTheCreatorsOwnPhoto_RemovesIt()
    {
        var property = await CreatePropertyAsync("Farm A", Creator, Assignee);
        var core = await GetCore();
        var creatorApp = As(Creator, core: core);
        var created = (await creatorApp.CreateTask(AppCreateRequest(property.Id, assigned: [Assignee]), Ctx())).Task;
        var upload = new List<UploadPhotoChunk>
        {
            new() { Meta = new UploadPhotoMeta { TaskId = created.Id, ContentType = "image/jpeg" } },
            new() { Chunk = ByteString.CopyFrom([1, 2, 3]) },
        };
        await creatorApp.UploadPhoto(new ChunkReader(upload), Ctx());
        var listed = (await ListAsync(Creator)).Single();
        Assert.That(listed.Photos, Has.Count.EqualTo(1));

        var request = AppUpdateRequest(listed);
        request.PhotoIds.Clear();
        var updated = (await creatorApp.UpdateTask(request, Ctx())).Task;

        Assert.That(updated.Photos, Is.Empty);
    }

    // ---------------------------------------------------------------------
    // Reference data (pickers)
    // ---------------------------------------------------------------------

    [Test]
    public async Task ListProperties_EmptyRequest_ReturnsAccessiblePropertiesByName()
    {
        var b = await CreatePropertyAsync("Zz Farm B", Creator);
        var a = await CreatePropertyAsync("Zz Farm A", Creator);
        var c = await CreatePropertyAsync("Zz Farm C", Outsider);
        var ours = new[] { a.Id, b.Id, c.Id }.Select(id => id.ToString()).ToHashSet();

        var response = await As(Creator).ListProperties(new ListAdhocPropertiesRequest(), Ctx());

        // Earlier tests' properties accumulate; assert on this test's three, in response order.
        Assert.That(response.Properties.Where(p => ours.Contains(p.Id)).Select(p => (p.Id, p.Name)),
            Is.EqualTo(new[] { (a.Id.ToString(), "Zz Farm A"), (b.Id.ToString(), "Zz Farm B") }));
    }

    [Test]
    public async Task ListAreas_ForAProperty_ReturnsItsAreasByName()
    {
        var property = await CreatePropertyAsync("Farm A", Creator);
        var silo = new AdhocArea { PropertyId = property.Id, Name = "Silo" };
        await silo.Create(BackendConfigurationPnDbContext!);
        var barn = new AdhocArea { PropertyId = property.Id, Name = "Barn" };
        await barn.Create(BackendConfigurationPnDbContext!);

        var response = await As(Creator).ListAreas(new ListAreasRequest { PropertyId = property.Id.ToString() }, Ctx());

        Assert.That(response.Areas.Select(x => (x.Id, x.PropertyId, x.Name)), Is.EqualTo(new[]
        {
            (barn.Id.ToString(), property.Id.ToString(), "Barn"),
            (silo.Id.ToString(), property.Id.ToString(), "Silo"),
        }));
    }

    [Test]
    public async Task ListWorkers_ForAProperty_ReturnsSiteIdsAndSiteNames()
    {
        var core = await GetCore();
        var sdkDbContext = core.DbContextHelper.GetDbContext();
        var language = await sdkDbContext.Languages.FirstAsync();
        var site = new Microting.eForm.Infrastructure.Data.Entities.Site
        {
            Name = "Jane Doe",
            LanguageId = language.Id,
            WorkflowState = Constants.WorkflowStates.Created,
        };
        await sdkDbContext.Sites.AddAsync(site);
        await sdkDbContext.SaveChangesAsync();
        var property = await CreatePropertyAsync("Farm A", Creator, site.Id);

        var response = await As(Creator, core: core).ListWorkers(new ListWorkersRequest { PropertyId = property.Id.ToString() }, Ctx());

        Assert.That(response.Workers.Select(w => (w.Id, w.DisplayName)), Does.Contain((site.Id.ToString(), "Jane Doe")));
    }

    [Test]
    public async Task Tags_ListCreateRenameDelete_AsTheAppCallsThem()
    {
        var global = new AdhocTagEntity { Name = "Electrical" };
        await global.Create(BackendConfigurationPnDbContext!);
        var foreign = new AdhocTagEntity { Name = "Someone else's", OwnerWorkerId = Outsider };
        await foreign.Create(BackendConfigurationPnDbContext!);
        var app = As(Creator);

        var created = (await app.CreateTag(new CreateTagRequest { Name = "  My tag " }, Ctx())).Tag;
        var renamed = (await app.RenameTag(new RenameTagRequest { Id = created.Id, Name = "Mine" }, Ctx())).Tag;
        var listed = (await app.ListTags(new ListTagsRequest(), Ctx())).Tags;
        var deleted = await app.DeleteTag(new DeleteTagRequest { Id = created.Id }, Ctx());
        var afterDelete = (await app.ListTags(new ListTagsRequest(), Ctx())).Tags;

        Assert.That((created.Name, created.IsUserTag), Is.EqualTo(("My tag", true)), "name is trimmed, own tags are user tags");
        Assert.That((renamed.Id, renamed.Name, renamed.IsUserTag), Is.EqualTo((created.Id, "Mine", true)));
        Assert.That(listed.Select(t => (t.Id, t.Name, t.IsUserTag)), Is.EqualTo(new[]
        {
            (global.Id.ToString(), "Electrical", false),
            (created.Id, "Mine", true),
        }));
        Assert.That(deleted, Is.EqualTo(new DeleteTagResponse()));
        Assert.That(afterDelete.Select(t => t.Id), Is.EqualTo(new[] { global.Id.ToString() }));
        Assert.That(await StatusOf(() => app.RenameTag(new RenameTagRequest { Id = global.Id.ToString(), Name = "x" }, Ctx())),
            Is.EqualTo(StatusCode.PermissionDenied), "a global tag is not the worker's to rename");
    }

    // ---------------------------------------------------------------------
    // In-memory gRPC streams
    // ---------------------------------------------------------------------

    private sealed class ChunkReader(IEnumerable<UploadPhotoChunk> items) : IAsyncStreamReader<UploadPhotoChunk>
    {
        private readonly Queue<UploadPhotoChunk> _items = new(items);

        public UploadPhotoChunk Current { get; private set; } = null!;

        public Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            if (_items.Count == 0) return Task.FromResult(false);
            Current = _items.Dequeue();
            return Task.FromResult(true);
        }
    }

    private sealed class ChunkWriter : IServerStreamWriter<PhotoChunk>
    {
        public List<PhotoChunk> Written { get; } = [];

        public WriteOptions? WriteOptions { get; set; }

        public Task WriteAsync(PhotoChunk message)
        {
            Written.Add(message);
            return Task.CompletedTask;
        }

        public Task WriteAsync(PhotoChunk message, CancellationToken cancellationToken) => WriteAsync(message);
    }
}
