#nullable enable
using System.Collections.Generic;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.WorkerTagMembership;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>GetCreatePolicy (spec §9.2, WS-K K6): the submit-only rule as the app's create form sees it.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceCreatePolicyTests : TestBaseSetup
{
    private const int Tag = 74901;

    private int _property;
    private int _employee;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        _employee = AdhocTestKit.NextSiteId();
        _property = await AdhocTestKit.PropertyWithAsync(db, _employee);
    }

    private BackendConfigurationAdhocService Sut(IWorkerTagMembershipService? tags = null) =>
        AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, tags: tags);

    private static (bool, bool, string) Shape(AdhocCreatePolicyModel p) => (p.Locked, p.IsLeader, p.Reason);

    [Test]
    public async Task GetCreatePolicy_RuleOff_IsUnlocked()
    {
        var policy = await Sut().GetCreatePolicy(AdhocTestKit.Worker(_employee, newClient: true), _property);

        Assert.That(Shape(policy), Is.EqualTo((false, false, "")));
    }

    [Test]
    public async Task GetCreatePolicy_RuleForAll_LocksAnEmployee()
    {
        await AdhocTestKit.EnableSubmitOnlyAsync(BackendConfigurationPnDbContext!);

        var policy = await Sut().GetCreatePolicy(AdhocTestKit.Worker(_employee, newClient: true), _property);

        Assert.That(Shape(policy), Is.EqualTo((true, false, "submit_only")));
    }

    [Test]
    public async Task GetCreatePolicy_GroupScopedRule_LocksPerProperty_AndNeverALeader()
    {
        var db = BackendConfigurationPnDbContext!;
        var (member, leader) = (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        await AdhocTestKit.GrantPropertyAccessAsync(db, _property, member);
        await AdhocTestKit.GrantPropertyAccessAsync(db, _property, leader);
        await AdhocTestKit.MakeLeaderAsync(db, leader);
        // The member also works on property Y, where the group has no live membership.
        var propertyY = await AdhocTestKit.PropertyWithAsync(db, member);
        await AdhocTestKit.EnableSubmitOnlyAsync(db, false, Tag);
        var sut = Sut(AdhocTestKit.Groups(_property, new Dictionary<int, int[]> { [Tag] = [member, leader] }));

        Assert.That(Shape(await sut.GetCreatePolicy(AdhocTestKit.Worker(member, true), _property)),
            Is.EqualTo((true, false, "submit_only")), "member on X");
        Assert.That(Shape(await sut.GetCreatePolicy(AdhocTestKit.Worker(member, true), propertyY)),
            Is.EqualTo((false, false, "")), "member on Y");
        Assert.That(Shape(await sut.GetCreatePolicy(AdhocTestKit.Worker(leader, true), _property)),
            Is.EqualTo((false, true, "")), "leader on X");
        Assert.That(Shape(await sut.GetCreatePolicy(AdhocTestKit.Worker(_employee, true), _property)),
            Is.EqualTo((false, false, "")), "outside the group on X");

        await new BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Rules.AdhocRuleService(db,
                new BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access.AdhocAccessResolver(db))
            .UpdateSubmitOnlyAsync(AdhocTestKit.Owner(), new AdhocRuleUpdateModel { Enabled = false, GroupIds = [Tag] });

        Assert.That(Shape(await sut.GetCreatePolicy(AdhocTestKit.Worker(member, true), _property)),
            Is.EqualTo((false, false, "")), "rule off");
    }

    [Test]
    public async Task GetCreatePolicy_NoRoleOnProperty_IsUnauthorized()
    {
        var stranger = AdhocTestKit.NextSiteId();

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().GetCreatePolicy(AdhocTestKit.Worker(stranger, newClient: true), _property));
    }
}
