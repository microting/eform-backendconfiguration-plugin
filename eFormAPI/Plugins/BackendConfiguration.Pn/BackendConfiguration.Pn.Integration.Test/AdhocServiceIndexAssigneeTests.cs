#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using SdkSite = Microting.eForm.Infrastructure.Data.Entities.Site;
using SdkTag = Microting.eForm.Infrastructure.Data.Entities.Tag;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>POST index (spec §17.1): the assignee filters and the assignee/group names and comment count per row.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceIndexAssigneeTests : TestBaseSetup
{
    /// <summary>Written before web creates without recipients landed in Til fordeling (WS-O O7): keep them in "ny".</summary>
    [SetUp]
    public Task KeepWebCreatesWithoutRecipientsInNew() =>
        AdhocTestKit.SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext!, false);

    private const int Team = 7401;

    private int _property;
    private int _otherProperty;
    private int _member;
    private int _other;

    private int _explicit;
    private int _viaGroup;
    private int _groupElsewhere;
    private int _unrelated;

    [SetUp]
    public async Task SetUpTasks()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        (_member, _other) = (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _member, _other);
        _otherProperty = await AdhocTestKit.PropertyWithAsync(db, _member, _other);

        var sut = Sut();
        var owner = AdhocTestKit.Owner();
        _explicit = (await sut.CreateTask(owner, Model(_property, [_member]))).Id;
        _viaGroup = (await sut.CreateTask(owner, Model(_property, groups: [Team]))).Id;
        _unrelated = (await sut.CreateTask(owner, Model(_property, [_other]))).Id;
        // Team has no member on the other property: assigned there behind the service's validation.
        _groupElsewhere = (await sut.CreateTask(owner, Model(_otherProperty, [_other]))).Id;
        await new AdhocTaskGroupAssignment { AdhocTaskId = _groupElsewhere, WorkerTagId = Team }.Create(db);
    }

    /// <summary>The member is in Team on the first property only.</summary>
    private BackendConfigurationAdhocService Sut(Microting.eFormApi.BasePn.Abstractions.IEFormCoreService? core = null) =>
        AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, core,
            tags: AdhocTestKit.Groups(_property, new Dictionary<int, int[]> { [Team] = [_member] }));

    private static AdhocTaskCreateModel Model(int propertyId, List<int>? assigned = null, List<int>? groups = null) =>
        new()
        {
            Title = "Skift filter",
            PropertyId = propertyId,
            AssignedWorkerIds = assigned ?? [],
            GroupIds = groups ?? [],
        };

    private async Task<AdhocTaskIndexResultModel> IndexAsync(AdhocTaskFiltersModel filters,
        BackendConfigurationAdhocService? sut = null)
    {
        filters.PageSize = 100;
        return await (sut ?? Sut()).IndexTasks(AdhocTestKit.Owner(), filters);
    }

    [Test]
    public async Task AssigneeSite_MatchesExplicitAndGroupMembership_OnThatPropertyOnly()
    {
        var result = await IndexAsync(new AdhocTaskFiltersModel { AssigneeSiteId = _member });

        Assert.That(result.Entities.Select(t => t.Id), Is.EquivalentTo(new[] { _explicit, _viaGroup }),
            "not the task of the same group on a property the member is not in the group on");
    }

    [Test]
    public async Task AssigneeGroup_MatchesTheGroup()
    {
        var result = await IndexAsync(new AdhocTaskFiltersModel { AssigneeGroupId = Team });

        Assert.That(result.Entities.Select(t => t.Id), Is.EquivalentTo(new[] { _viaGroup, _groupElsewhere }));
    }

    [Test]
    public async Task Filters_ChangeTheTabCounts()
    {
        var all = await IndexAsync(new AdhocTaskFiltersModel { Tab = 0 });
        var filtered = await IndexAsync(new AdhocTaskFiltersModel { Tab = 0, AssigneeSiteId = _member });

        Assert.That((all.OpenCount, filtered.OpenCount, filtered.Total), Is.EqualTo((4, 2, 2)));
    }

    [Test]
    public async Task Rows_CarryAssigneeNamesGroupNamesAndCommentCount()
    {
        var db = BackendConfigurationPnDbContext!;
        var core = await GetCore();
        await using var sdk = core.DbContextHelper.GetDbContext();
        var site = new SdkSite { Name = "Jane Doe", WorkflowState = Constants.WorkflowStates.Created };
        var tag = new SdkTag { Name = "Teknik", WorkflowState = Constants.WorkflowStates.Created };
        await sdk.Sites.AddAsync(site);
        await sdk.Tags.AddAsync(tag);
        await sdk.SaveChangesAsync();
        await AdhocTestKit.GrantPropertyAccessAsync(db, _property, site.Id);
        var sut = AdhocTestKit.CreateSut(db, AdhocTestKit.CoreHelperFor(core),
            tags: AdhocTestKit.Groups(_property, new Dictionary<int, int[]> { [tag.Id] = [_member] }));
        var task = await sut.CreateTask(AdhocTestKit.Owner(), Model(_property, [site.Id], [tag.Id]));
        await sut.AddComment(AdhocTestKit.Owner(), task.Id, "Første");
        await sut.AddComment(AdhocTestKit.Owner(), task.Id, "Anden");

        var row = (await IndexAsync(new AdhocTaskFiltersModel { AssigneeGroupId = tag.Id }, sut)).Entities.Single();

        Assert.That(row.AssigneeNames, Is.EqualTo(new[] { "Jane Doe" }));
        Assert.That(row.GroupNames, Is.EqualTo(new[] { "Teknik" }));
        Assert.That(row.CommentCount, Is.EqualTo(2));
    }
}
