#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Adhoc;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The S6 app contract end to end (WS-K): the call sequence flutter-adhoc makes against its fake server
/// (<c>test/support/fake_adhoc_server.dart</c>) - open the create wizard, create, list, open a task - as a new client
/// over the real service, database and SDK groups.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocGrpcAppContractTests : TestBaseSetup
{
    private int _property;
    private int _creator;
    private int _recipient;
    private int _tag;
    private IEFormCoreService _core = null!;
    private IWorkerTagMembershipService _tags = null!;

    private readonly List<BackendConfigurationPnDbContext> _freshContexts = [];

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        (_creator, _recipient) = (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _creator, _recipient);

        var core = await GetCore();
        await using var sdk = core.DbContextHelper.GetDbContext();
        var tag = new Tag { Name = "Teknik", WorkflowState = Constants.WorkflowStates.Created };
        await sdk.Tags.AddAsync(tag);
        await sdk.SaveChangesAsync();
        _tag = tag.Id;
        _core = AdhocTestKit.CoreHelperFor(core);
        _tags = AdhocTestKit.Groups(_property, new Dictionary<int, int[]> { [_tag] = [_recipient] });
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

    private static AdhocCallContext NewClient() => new(AdhocTestKit.NewClientVersion);

    /// <summary>The app signed in as <paramref name="site"/>, on its own context as a separate request has.</summary>
    private AdhocGrpcService As(int site)
    {
        var db = CreateFreshBackendConfigurationDbContext();
        _freshContexts.Add(db);
        return AdhocTestKit.GrpcAs(db, BaseDbContext, site, _core, tags: _tags);
    }

    private string Property => _property.ToString(CultureInfo.InvariantCulture);

    [Test]
    public async Task AppSession_NewClient_MatchesTheFakeServersShapes()
    {
        // 1. The create wizard asks for the policy and the groups of the property.
        var policy = await As(_creator).GetCreatePolicy(new GetCreatePolicyRequest { PropertyId = Property }, NewClient());
        Assert.That((policy.Locked, policy.Reason), Is.EqualTo((false, "")));

        var groups = await As(_creator).ListGroups(new ListGroupsRequest { PropertyId = Property }, NewClient());
        Assert.That(groups.Groups, Has.Count.EqualTo(1));
        Assert.That(groups.Groups[0].Id, Is.EqualTo(_tag.ToString(CultureInfo.InvariantCulture)));
        Assert.That(groups.Groups[0].Name, Is.EqualTo("Teknik"));
        Assert.That(groups.Groups[0].MemberSiteIds, Is.EqualTo(new[] { _recipient.ToString(CultureInfo.InvariantCulture) }));

        // 2. Create for the group.
        var create = new CreateTaskRequest
        {
            Title = "Skift filter",
            PropertyId = Property,
            ClientRequestId = Guid.NewGuid().ToString(),
        };
        create.GroupIds.Add(groups.Groups[0].Id);
        var created = (await As(_creator).CreateTask(create, NewClient())).Task;
        Assert.That(created.GroupIds, Is.EqualTo(new[] { groups.Groups[0].Id }));
        Assert.That(created.SeenByMe, Is.False);

        // 3. The recipient's first sync: today's list, then a full resync for a stale cursor.
        var full = await As(_recipient).ListTasks(new ListTasksRequest { Cursor = "" }, NewClient());
        Assert.That(full.Tasks, Has.Some.Matches<AdhocTask>(t => t.Id == created.Id && !t.SeenByMe));
        var stale = DateTime.UtcNow.AddDays(-60).Ticks.ToString(CultureInfo.InvariantCulture);
        var resync = await As(_recipient).ListTasks(new ListTasksRequest { Cursor = stale }, NewClient());
        Assert.That(resync.FullResync, Is.True);
        Assert.That(resync.NextCursor, Is.Not.Empty);

        // 4. The recipient opens the task; the outbox may send the marker twice.
        var seenRequest = new MarkSeenRequest { TaskId = created.Id };
        Assert.That(await As(_recipient).MarkSeen(seenRequest, NewClient()), Is.EqualTo(new MarkSeenResponse()));
        Assert.That(await As(_recipient).MarkSeen(seenRequest, NewClient()), Is.EqualTo(new MarkSeenResponse()));

        // 5. The next delta carries the task as seen.
        var delta = await As(_recipient).ListTasks(new ListTasksRequest { Cursor = resync.NextCursor }, NewClient());
        Assert.That(delta.Tasks, Has.Some.Matches<AdhocTask>(t => t.Id == created.Id && t.SeenByMe));
        Assert.That(delta.VisibleTaskIds, Does.Contain(created.Id));
        Assert.That(delta.RemovedTaskIds, Is.Empty);
    }

    [Test]
    public async Task AppSession_RuleOn_CreateAfterLockedPolicy_IsASubmission()
    {
        await AdhocTestKit.EnableSubmitOnlyAsync(BackendConfigurationPnDbContext!);

        var policy = await As(_creator).GetCreatePolicy(new GetCreatePolicyRequest { PropertyId = Property }, NewClient());
        Assert.That((policy.Locked, policy.IsLeader, policy.Reason), Is.EqualTo((true, false, "submit_only")));

        var create = new CreateTaskRequest
        {
            Title = "Skift filter",
            PropertyId = Property,
            ClientRequestId = Guid.NewGuid().ToString(),
        };
        create.AssignedWorkerIds.Add(_recipient.ToString(CultureInfo.InvariantCulture));
        var created = (await As(_creator).CreateTask(create, NewClient())).Task;

        Assert.That(created.Status, Is.EqualTo(AdhocStatus.ToDistribute));
        Assert.That(created.AssignedWorkerIds, Is.Empty);
    }
}
