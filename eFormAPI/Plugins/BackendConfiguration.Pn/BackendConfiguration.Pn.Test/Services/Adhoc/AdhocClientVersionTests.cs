#nullable enable
using System;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services.Adhoc;

/// <summary>The x-adhoc-client-version parser and the dated cutoff rule (decision J13, spec §10.5).</summary>
[TestFixture]
public class AdhocClientVersionTests
{
    private static readonly DateTime Now = new(2027, 3, 2, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Past = Now.AddDays(-1);
    private static readonly DateTime Future = Now.AddDays(1);

    [TestCase("2.0.0", 2, 0, 0, 0)]
    [TestCase("2.0.0+17", 2, 0, 0, 17)]
    [TestCase(" 2.1.3+4 ", 2, 1, 3, 4)]
    public void TryParse_Accepts(string raw, int major, int minor, int patch, int build)
    {
        Assert.That(AdhocClientVersion.TryParse(raw, out var version), Is.True);
        Assert.That(version, Is.EqualTo(new AdhocClientVersion(major, minor, patch, build)));
    }

    [TestCase("")]
    [TestCase(null)]
    [TestCase("2.0")]
    [TestCase("v2.0.0")]
    [TestCase("2.0.0+x")]
    [TestCase("2.0.0.1")]
    [TestCase("-1.0.0")]
    public void TryParse_Refuses(string? raw)
    {
        Assert.That(AdhocClientVersion.TryParse(raw, out _), Is.False);
    }

    [Test]
    public void FirstM6ReleaseVersion_IsTheParsedConstant()
    {
        Assert.That(AdhocClientVersion.TryParse(AdhocClientVersion.FirstM6Release, out var parsed), Is.True);
        Assert.That(AdhocClientVersion.FirstM6ReleaseVersion, Is.EqualTo(parsed));
    }

    private static object?[] Cases() =>
    [
        new object?[] { null, "2.0.0", Past, true },
        new object?[] { "garbage", "2.0.0", Past, true },
        new object?[] { "1.9.9+40", "2.0.0", Past, true },
        new object?[] { "2.0.0", "2.0.0+5", Past, true },
        new object?[] { "2.0.0+5", "2.0.0+5", Past, false },
        new object?[] { "2.1.0", "2.0.0+5", Past, false },
        new object?[] { "1.0.0", "2.0.0", Future, false },
        new object?[] { "1.0.0", "", Past, false },
        new object?[] { "1.0.0", "2.0.0", null, false },
        new object?[] { "1.0.0", "garbage", Past, false },
        new object?[] { null, "2.0.0", Now, true },
    ];

    [TestCaseSource(nameof(Cases))]
    public void IsUnsupported(string? client, string? min, DateTime? cutoff, bool expected)
    {
        Assert.That(AdhocClientVersion.IsUnsupported(client, min, cutoff, Now), Is.EqualTo(expected));
    }
}
