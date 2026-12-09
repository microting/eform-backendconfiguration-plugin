#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Data.Seed;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Rules;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The submit-only rule (spec §9): the evaluator (J1), the Regler endpoints (J15, oldClientInstalls30d J14) and the
/// insert-if-missing seed (§4.5).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocRuleServiceTests : TestBaseSetup
{
    private const int Tag = 4711;

    private int _property;
    private int _employee;
    private int _leader;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await db.DeviceTokens.ExecuteDeleteAsync();
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.MinClientVersionName, null);
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.FirstUpgradedClientVersionName, null);
        _employee = AdhocTestKit.NextSiteId();
        _leader = AdhocTestKit.NextSiteId();
        _property = await AdhocTestKit.PropertyWithAsync(db, _employee, _leader);
        await AdhocTestKit.MakeLeaderAsync(db, _leader);
    }

    private AdhocRuleService Rules() =>
        new(BackendConfigurationPnDbContext!, new AdhocAccessResolver(BackendConfigurationPnDbContext!));

    private async Task<bool> LockedAsync(AdhocActor actor, IWorkerTagMembershipService? tags = null, int? propertyId = null)
    {
        var db = BackendConfigurationPnDbContext!;
        var access = await new AdhocAccessResolver(db).ResolveAsync(actor);
        return await new AdhocRuleEvaluator(db, tags ?? AdhocTestKit.NoGroups())
            .IsLockedAsync(access, propertyId ?? _property);
    }

    // --- evaluator ---

    [Test]
    public async Task Locked_OnlyWhenEnabled()
    {
        await Rules().UpdateSubmitOnlyAsync(AdhocTestKit.Owner(), new AdhocRuleUpdateModel { AppliesToAll = true });
        Assert.That(await LockedAsync(AdhocTestKit.Worker(_employee)), Is.False, "seeded off");

        await AdhocTestKit.EnableSubmitOnlyAsync(BackendConfigurationPnDbContext!);
        Assert.That(await LockedAsync(AdhocTestKit.Worker(_employee)), Is.True);
    }

    [Test]
    public async Task Locked_AppliesToAll_LocksEmployees_NotLeaders()
    {
        await AdhocTestKit.EnableSubmitOnlyAsync(BackendConfigurationPnDbContext!);

        Assert.That(await LockedAsync(AdhocTestKit.Worker(_employee)), Is.True);
        Assert.That(await LockedAsync(AdhocTestKit.Worker(_leader)), Is.False, "app leader");
        Assert.That(await LockedAsync(AdhocTestKit.Owner()), Is.False, "web owner");
    }

    [Test]
    public async Task Locked_Groups_UseLiveMembersOnTheProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        var other = await AdhocTestKit.PropertyWithAsync(db, _employee);
        await AdhocTestKit.EnableSubmitOnlyAsync(db, false, Tag);
        var tags = AdhocTestKit.NoGroups();
        tags.GetLiveMemberSiteIdsOnPropertyAsync(Arg.Is<IReadOnlyCollection<int>>(c => c.SequenceEqual(new[] { Tag })),
                _property, Arg.Any<CancellationToken>())
            .Returns(_ => new HashSet<int> { _employee });

        Assert.That(await LockedAsync(AdhocTestKit.Worker(_employee), tags), Is.True, "member on the property");
        Assert.That(await LockedAsync(AdhocTestKit.Worker(_employee), tags, other), Is.False,
            "the same group on another property has no live member there");
    }

    [Test]
    public async Task Locked_MissingRow_IsUnlocked()
    {
        Assert.That(await LockedAsync(AdhocTestKit.Worker(_employee)), Is.False);
    }

    // --- REST ---

    [Test]
    public async Task Get_MissingRow_IsOffForEveryone_WithoutWriting()
    {
        var rule = await Rules().GetSubmitOnlyAsync(AdhocTestKit.Worker(_employee));

        Assert.That((rule.Key, rule.Enabled, rule.AppliesToAll, rule.GroupIds.Count),
            Is.EqualTo(("submit_only", false, true, 0)));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocRules.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Update_GroupsClearAppliesToAll_AndBack()
    {
        var owner = AdhocTestKit.Owner();

        var groups = await Rules().UpdateSubmitOnlyAsync(owner,
            new AdhocRuleUpdateModel { Enabled = true, AppliesToAll = true, GroupIds = [Tag, Tag + 1] });
        Assert.That((groups.AppliesToAll, groups.GroupIds), Is.EqualTo((false, new List<int> { Tag, Tag + 1 })));

        var all = await Rules().UpdateSubmitOnlyAsync(owner,
            new AdhocRuleUpdateModel { Enabled = true, AppliesToAll = true });
        Assert.That((all.AppliesToAll, all.GroupIds.Count), Is.EqualTo((true, 0)));

        // The removed (rule, Tag) row is revived, not inserted again (the unique index includes removed rows).
        var back = await Rules().UpdateSubmitOnlyAsync(owner,
            new AdhocRuleUpdateModel { Enabled = true, GroupIds = [Tag] });
        Assert.That((back.AppliesToAll, back.GroupIds), Is.EqualTo((false, new List<int> { Tag })));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocRuleGroups.CountAsync(g => g.WorkerTagId == Tag),
            Is.EqualTo(1));
    }

    [Test]
    public async Task Update_EnabledWithoutScope_IsRefused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Rules().UpdateSubmitOnlyAsync(AdhocTestKit.Owner(),
            new AdhocRuleUpdateModel { Enabled = true, AppliesToAll = false }));
    }

    [Test]
    public async Task Update_ByEmployee_IsRefused()
    {
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => Rules().UpdateSubmitOnlyAsync(
            AdhocTestKit.Worker(_employee), new AdhocRuleUpdateModel { Enabled = true, AppliesToAll = true }));
    }

    [Test]
    public async Task Get_CountsOldClientInstalls30d()
    {
        var db = BackendConfigurationPnDbContext!;
        var now = DateTime.UtcNow;
        await TokenAsync("adhoc", "install-old", "1.4.0", now.AddDays(-3));
        await TokenAsync("adhoc", "install-new", "2.0.0", now.AddDays(-3));
        await TokenAsync("adhoc", "install-gone", "1.4.0", now.AddDays(-40));
        await TokenAsync("eform", "install-eform", "1.0.0", now.AddDays(-3));
        await TokenAsync("adhoc", "install-garbage", "dev", now.AddDays(-1));

        Assert.That((await Rules().GetSubmitOnlyAsync(AdhocTestKit.Owner())).OldClientInstalls30d, Is.EqualTo(2),
            "1.4.0 seen 3 days ago and an unparsable version; not 2.0.0, not 40 days ago, not another app");

        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.MinClientVersionName, "2.1.0");
        Assert.That((await Rules().GetSubmitOnlyAsync(AdhocTestKit.Owner())).OldClientInstalls30d, Is.EqualTo(3),
            "the minimum version replaces the first upgraded release");

        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.MinClientVersionName, null);
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.FirstUpgradedClientVersionName, "1.0.0");
        Assert.That((await Rules().GetSubmitOnlyAsync(AdhocTestKit.Owner())).OldClientInstalls30d, Is.EqualTo(1),
            "the first-upgraded setting moves the threshold; only the unparsable install stays old");
    }

    [Test]
    public async Task Seed_InsertsSubmitOnlyOnce()
    {
        var db = BackendConfigurationPnDbContext!;
        BackendConfigurationPluginSeed.SeedData(db);
        BackendConfigurationPluginSeed.SeedData(db);

        var rules = await db.AdhocRules.AsNoTracking().Where(r => r.Key == AdhocRuleKeys.SubmitOnly).ToListAsync();
        Assert.That(rules, Has.Count.EqualTo(1));
        Assert.That((rules[0].Enabled, rules[0].AppliesToAll, rules[0].WorkflowState),
            Is.EqualTo((false, true, Constants.WorkflowStates.Created)));
    }

    private Task TokenAsync(string appId, string installationId, string version, DateTime lastSeen) =>
        new DeviceToken
        {
            AppId = appId,
            InstallationId = installationId,
            SdkSiteId = _employee,
            AppVersion = version,
            LastSeenAt = lastSeen,
        }.Create(BackendConfigurationPnDbContext!);
}
