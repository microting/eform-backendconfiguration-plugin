#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using BackendConfiguration.Pn.Services.ComplianceSharedCalendar;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The public calendar's brake (spec section 5 "Brake"): 10 requests a minute per client, keyed on the client found
/// by the host's trusted X-Forwarded-For walk (Review Focus 1), in a table capped at 10 000 keys.
/// </summary>
[TestFixture]
public class SharedCalendarBrakeTests
{
    private const string Ingress = "10.0.0.5";

    private static readonly IReadOnlyList<IPNetwork> DefaultTrusted =
        SharedCalendarBrake.DefaultTrustedProxies.Select(IPNetwork.Parse).ToList();

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static HttpContext Request(string? peer, string? forwardedFor = null)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = peer == null ? null : IPAddress.Parse(peer);
        if (forwardedFor != null)
        {
            context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        }

        return context;
    }

    private static SharedCalendarBrake Brake(TimeProvider clock, Dictionary<string, string?>? settings = null) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build(), clock);

    [Test]
    public void Brake_EleventhInAMinute_Refused_OtherClientAllowed_NextMinuteAllowed()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 19, 8, 0, 0, TimeSpan.Zero));
        var brake = Brake(clock);

        for (var i = 0; i < 10; i++)
        {
            Assert.That(brake.TryEnter(Request("203.0.113.5")), Is.True, $"request {i + 1}");
            clock.Now = clock.Now.AddSeconds(5);
        }

        Assert.That(brake.TryEnter(Request("203.0.113.5")), Is.False, "the eleventh within the minute");
        Assert.That(brake.TryEnter(Request("203.0.113.6")), Is.True, "another client is not braked");
        Assert.That(brake.TryEnter(Request(Ingress, "203.0.113.7")), Is.True,
            "nor a client behind the ingress");

        clock.Now = new DateTimeOffset(2026, 12, 19, 8, 1, 0, TimeSpan.Zero);
        Assert.That(brake.TryEnter(Request("203.0.113.5")), Is.True, "a new minute");
    }

    [Test]
    public void Brake_BehindTheIngress_TenRequestsOfOneClientDoNotLockOthers()
    {
        var clock = new FakeClock(DateTimeOffset.UnixEpoch);
        var brake = Brake(clock);

        for (var i = 0; i < 10; i++)
        {
            Assert.That(brake.TryEnter(Request(Ingress, "198.51.100.1")), Is.True);
        }

        Assert.That(brake.TryEnter(Request(Ingress, "198.51.100.1")), Is.False);
        Assert.That(brake.TryEnter(Request(Ingress, "198.51.100.2")), Is.True, "Review Focus 1");
    }

    [Test]
    public void Brake_TableStaysUnderCap()
    {
        var clock = new FakeClock(DateTimeOffset.UnixEpoch);
        var brake = Brake(clock);
        for (var i = 0; i < 10; i++)
        {
            brake.TryEnter(Request("203.0.113.5"));
        }

        Assert.That(brake.TryEnter(Request("203.0.113.5")), Is.False);

        for (var i = 0; i < SharedCalendarBrake.MaxClients + 500; i++)
        {
            clock.Now = clock.Now.AddTicks(1);
            Assert.That(brake.TryEnter(Request(new IPAddress(0x0A000000u + (uint)i + 1).ToString())), Is.True);
            Assert.That(brake.TrackedClients, Is.LessThanOrEqualTo(SharedCalendarBrake.MaxClients));
        }

        Assert.That(brake.TrackedClients, Is.EqualTo(SharedCalendarBrake.MaxClients));
        Assert.That(brake.TryEnter(Request("203.0.113.5")), Is.True, "the oldest key was dropped first");
    }

    [Test]
    public void Brake_ExpiredWindowsAreDropped()
    {
        var clock = new FakeClock(DateTimeOffset.UnixEpoch);
        var brake = Brake(clock);
        brake.TryEnter(Request("203.0.113.5"));
        brake.TryEnter(Request("203.0.113.6"));

        clock.Now = clock.Now.AddMinutes(1);
        brake.TryEnter(Request("203.0.113.7"));

        Assert.That(brake.TrackedClients, Is.EqualTo(1));
    }

    [Test]
    public void Brake_ReadsTheHostSettings()
    {
        var clock = new FakeClock(DateTimeOffset.UnixEpoch);
        var brake = Brake(clock, new Dictionary<string, string?>
        {
            ["LoginRateLimit:TrustedProxies:0"] = "203.0.113.0/24",
            ["LoginRateLimit:ForwardLimit"] = "2"
        });

        // 10.0.0.5 is no longer trusted: its X-Forwarded-For is ignored, so both share the ingress key.
        for (var i = 0; i < 10; i++)
        {
            brake.TryEnter(Request(Ingress, "198.51.100.1"));
        }

        Assert.That(brake.TryEnter(Request(Ingress, "198.51.100.2")), Is.False);
        // Two trusted hops are walked.
        for (var i = 0; i < 10; i++)
        {
            Assert.That(brake.TryEnter(Request("203.0.113.1", "198.51.100.3, 203.0.113.2")), Is.True);
        }

        Assert.That(brake.TryEnter(Request("203.0.113.9", "198.51.100.3, 203.0.113.4")), Is.False,
            "keyed on 198.51.100.3, two hops in");
    }

    [TestCase("203.0.113.5", null, 1, "203.0.113.5", TestName = "ClientKey_NoXff")]
    [TestCase("203.0.113.5", "2.2.2.2", 1, "203.0.113.5", TestName = "ClientKey_UntrustedPeerWithXff_Ignored")]
    [TestCase(Ingress, "198.51.100.9", 1, "198.51.100.9", TestName = "ClientKey_BehindTrustedProxy_ForwardedClient")]
    [TestCase("127.0.0.1", "198.51.100.9", 1, "198.51.100.9", TestName = "ClientKey_BehindLoopbackProxy_ForwardedClient")]
    [TestCase(Ingress, "6.6.6.6, 2.2.2.2", 1, "2.2.2.2", TestName = "ClientKey_SpoofedFirstEntry_Ignored")]
    [TestCase(Ingress, "6.6.6.6, 2.2.2.2, 10.0.0.7", 2, "2.2.2.2", TestName = "ClientKey_ForwardLimit2")]
    [TestCase(Ingress, "6.6.6.6, 2.2.2.2, 10.0.0.7", 1, "10.0.0.7", TestName = "ClientKey_ForwardLimit1_OneHop")]
    [TestCase(Ingress, "2.2.2.2, garbage, 10.0.0.7", 3, "10.0.0.7", TestName = "ClientKey_UnparsableEntry_StopsTheWalk")]
    [TestCase(Ingress, "not-an-ip", 1, Ingress, TestName = "ClientKey_UnparsableOnlyEntry_KeysOnPeer")]
    [TestCase(Ingress, "2.2.2.2:4711", 1, "2.2.2.2", TestName = "ClientKey_EntryWithPort")]
    [TestCase("::ffff:203.0.113.5", null, 1, "203.0.113.5", TestName = "ClientKey_V4MappedPeer")]
    [TestCase("2001:db8:1:2:aaaa::1", null, 1, "2001:db8:1:2::/64", TestName = "ClientKey_Ipv6Per64")]
    [TestCase(Ingress, "[2001:db8:1:2:bbbb::9]:443", 1, "2001:db8:1:2::/64", TestName = "ClientKey_Ipv6ForwardedPer64")]
    [TestCase(null, "198.51.100.9", 1, "-", TestName = "ClientKey_NoPeer")]
    public void ClientKey_Cases(string? peer, string? forwardedFor, int forwardLimit, string expected)
    {
        var address = peer == null ? null : IPAddress.Parse(peer);

        Assert.That(SharedCalendarBrake.ClientKey(address, forwardedFor, DefaultTrusted, forwardLimit),
            Is.EqualTo(expected));
    }

    [Test]
    public void ClientKey_Ipv6SamePer64_ShareAKey()
    {
        var a = SharedCalendarBrake.ClientKey(IPAddress.Parse("2001:db8:1:2:aaaa::1"), null, DefaultTrusted, 1);
        var b = SharedCalendarBrake.ClientKey(IPAddress.Parse("2001:db8:1:2:cccc::9"), null, DefaultTrusted, 1);
        var other = SharedCalendarBrake.ClientKey(IPAddress.Parse("2001:db8:1:3::1"), null, DefaultTrusted, 1);

        Assert.That(a, Is.EqualTo(b));
        Assert.That(other, Is.Not.EqualTo(a));
    }

    [Test]
    public void DefaultTrustedProxies_AreTheHostDefaults()
    {
        Assert.That(SharedCalendarBrake.DefaultTrustedProxies,
            Is.EqualTo(new[] { "127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16" }));
    }
}
