#nullable enable
using System;
using BackendConfiguration.Pn.Hubs;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Hubs;

/// <summary>
/// The login sites a connection's per-site adhoc revokes match on
/// (<see cref="LiveConnectionRegistry.SetLoginSites"/>): they only grow while
/// the connection holds an adhoc group, so a site that granted a membership
/// keeps matching its revoke; with no adhoc group held a new set replaces it.
/// </summary>
[TestFixture]
public class LiveConnectionRegistryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private static readonly string Property5 = LiveHubContract.AdhocPropertyGroup(5);

    private LiveConnectionRegistry _registry = null!;

    [SetUp]
    public void SetUp()
    {
        _registry = new LiveConnectionRegistry(new FixedClock());
        Assert.That(_registry.TryConnect("c", 7, Now.AddHours(1), () => { }, LiveHubLimits.MaxConnectionsPerUser), Is.True);
        _registry.SetSite("c", 0);
    }

    [Test]
    public void A_smaller_rejoin_while_holding_an_adhoc_property_keeps_the_earlier_sites()
    {
        _registry.SetLoginSites("c", [1, 2]);
        _registry.Joined("c", Property5);

        _registry.SetLoginSites("c", [1]);
        _registry.RevokeAdhocProperty(2, Property5);

        Assert.That(_registry.IsIn("c", Property5), Is.False, "site 2 granted the membership; its revoke still matches");
    }

    [Test]
    public void A_smaller_rejoin_while_holding_an_adhoc_site_group_keeps_the_earlier_sites()
    {
        _registry.SetLoginSites("c", [1, 2]);
        _registry.Joined("c", LiveHubContract.AdhocSiteGroup(1));
        _registry.SetLoginSites("c", [1]);
        _registry.Joined("c", Property5);

        _registry.RevokeAdhocProperty(2, Property5);

        Assert.That(_registry.IsIn("c", Property5), Is.False);
    }

    [Test]
    public void With_no_adhoc_group_held_a_rejoin_replaces_the_sites()
    {
        _registry.SetLoginSites("c", [1, 2]);
        _registry.Joined("c", LiveHubContract.PropertyGroup(5)); // an eform group does not hold the sites

        _registry.SetLoginSites("c", [1]);
        _registry.Joined("c", Property5);

        _registry.RevokeAdhocProperty(2, Property5);
        Assert.That(_registry.IsIn("c", Property5), Is.True, "site 2 is no longer one of the login's sites");

        _registry.RevokeAdhocProperty(1, Property5);
        Assert.That(_registry.IsIn("c", Property5), Is.False);
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
