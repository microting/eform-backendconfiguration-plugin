#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Grpc.Core;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using CreateTaskRequest = BackendConfiguration.Pn.Grpc.Adhoc.CreateTaskRequest;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The recipients of a task (spec §13.3, decisions J5/J6), group validation on create, GET groups and the group ids on
/// reads.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceRecipientsTests : TestBaseSetup
{
    /// <summary>Written before web creates without recipients landed in Til fordeling (WS-O O7): keep them in "ny".</summary>
    [SetUp]
    public Task KeepWebCreatesWithoutRecipientsInNew() =>
        AdhocTestKit.SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext!, false);

    private const int Team = 7001;
    private const int EmptyTeam = 7002;

    private int _property;
    private int _a;
    private int _b;
    private int _c;
    private int _disabled;
    private int _outsider;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        (_a, _b, _c, _disabled, _outsider) = (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(),
            AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _a, _b, _c);
        await AdhocTestKit.GrantPropertyAccessAsync(db, _property, _disabled, taskManagementEnabled: false);
        await AdhocTestKit.PropertyWithAsync(db, _outsider);
    }

    private IWorkerTagMembershipService Tags() =>
        AdhocTestKit.Groups(_property, new Dictionary<int, int[]> { [Team] = [_b, _disabled] });

    private BackendConfigurationAdhocService Sut(IWorkerTagMembershipService? tags = null,
        Microting.eFormApi.BasePn.Abstractions.IEFormCoreService? core = null) =>
        AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, core, tags: tags ?? Tags());

    [Test]
    public async Task Effective_UnionsSitesGroupsAndEveryone_OnThePropertyOnly()
    {
        var sut = Sut();

        Assert.That(await sut.EffectiveRecipientsAsync(_property, [_a, _outsider], [Team], 0),
            Is.EquivalentTo(new[] { _a, _b, _disabled }), "the outsider has no PropertyWorkers row here");
        Assert.That(await sut.EffectiveRecipientsAsync(_property, [], [], 1),
            Is.EquivalentTo(new[] { _a, _b, _c, _disabled }), "everyone = every property worker");
        Assert.That(await sut.EffectiveRecipientsAsync(_property, [], [], 0), Is.Empty);
    }

    [Test]
    public async Task Effective_FiltersTaskManagementDisabled_OnlyWhenEnforced()
    {
        Assert.That(await Sut().EffectiveRecipientsAsync(_property, [_disabled], [Team], 0),
            Is.EquivalentTo(new[] { _b, _disabled }));

        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, true);
        Assert.That(await Sut().EffectiveRecipientsAsync(_property, [_disabled], [Team], 0),
            Is.EquivalentTo(new[] { _b }));
        Assert.That(await Sut().EffectiveRecipientsAsync(_property, [], [], 1),
            Is.EquivalentTo(new[] { _a, _b, _c }));
    }

    [Test]
    public async Task Validate_RefusesEmpty_UnknownSite_EmptyGroup()
    {
        var sut = Sut();

        var empty = await Assert.ThrowsAsync<ArgumentException>(() =>
            sut.ValidateRecipientsAsync(_property, [], [], true));
        Assert.That(empty!.Message, Does.Contain("at least one"));
        var site = await Assert.ThrowsAsync<ArgumentException>(() =>
            sut.ValidateRecipientsAsync(_property, [_a, _outsider], [], true));
        Assert.That(site!.Message, Does.Contain(_outsider.ToString()));
        var group = await Assert.ThrowsAsync<ArgumentException>(() =>
            sut.ValidateRecipientsAsync(_property, [], [Team, EmptyTeam], true));
        Assert.That(group!.Message, Does.Contain(EmptyTeam.ToString()));

        await Assert.DoesNotThrowAsync(() => sut.ValidateRecipientsAsync(_property, [_a], [Team], true));
        await Assert.DoesNotThrowAsync(() => sut.ValidateRecipientsAsync(_property, [], [], false));
    }

    [Test]
    public async Task Validate_RefusesTaskManagementDisabledSite_WhenEnforced()
    {
        await Assert.DoesNotThrowAsync(() => Sut().ValidateRecipientsAsync(_property, [_disabled], [], true));

        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, true);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Sut().ValidateRecipientsAsync(_property, [_disabled], [], true));
    }

    [Test]
    public async Task CreateWithEmptyGroup_IsInvalidArgument()
    {
        var grpc = AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, _a, tags: Tags());
        var request = new CreateTaskRequest
        {
            Title = "Leaking tap",
            PropertyId = _property.ToString(),
            ClientRequestId = Guid.NewGuid().ToString(),
        };
        request.GroupIds.Add(EmptyTeam.ToString());

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            grpc.CreateTask(request, new AdhocCallContext(AdhocTestKit.NewClientVersion)));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.InvalidArgument));
        Assert.That(ex.Status.Detail, Does.Contain(EmptyTeam.ToString()));
    }

    [Test]
    public async Task GetTask_ReturnsGroupIds()
    {
        var created = await Sut().CreateTask(AdhocTestKit.Owner(), new AdhocTaskCreateModel
        {
            Title = "Leaking tap",
            PropertyId = _property,
            GroupIds = [Team],
        });

        Assert.That(created.GroupIds, Is.EqualTo(new[] { Team }));
        Assert.That((await Sut().GetTask(AdhocTestKit.Owner(), created.Id)).GroupIds, Is.EqualTo(new[] { Team }));
    }

    [Test]
    public async Task ListGroups_ReturnsLiveGroupsWithMembers_AndRefusesAStranger()
    {
        var core = await GetCore();
        await using var sdk = core.DbContextHelper.GetDbContext();
        var names = new[] { "Øst", "Teknik", "Ældre" };
        var ids = new List<int>();
        foreach (var name in names)
        {
            var tag = new Tag { Name = name, WorkflowState = Constants.WorkflowStates.Created };
            await sdk.Tags.AddAsync(tag);
            await sdk.SaveChangesAsync();
            ids.Add(tag.Id);
        }

        var removed = new Tag { Name = "Gone", WorkflowState = Constants.WorkflowStates.Removed };
        await sdk.Tags.AddAsync(removed);
        await sdk.SaveChangesAsync();

        var tags = AdhocTestKit.Groups(_property, new Dictionary<int, int[]>
        {
            [ids[0]] = [_b, _a],
            [ids[1]] = [_c],
            [ids[2]] = [_a],
            [removed.Id] = [_a],
        });
        var sut = Sut(tags, AdhocTestKit.CoreHelperFor(core));

        var groups = await sut.ListGroups(AdhocTestKit.Worker(_a), _property);

        // Danish order: T < Æ < Ø; the removed tag is left out.
        Assert.That(groups.Select(g => g.Name), Is.EqualTo(new[] { "Teknik", "Ældre", "Øst" }));
        Assert.That(groups.Single(g => g.Name == "Øst").MemberSiteIds, Is.EqualTo(new[] { _a, _b }.Order()));
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            sut.ListGroups(AdhocTestKit.Worker(_outsider), _property));
    }
}
