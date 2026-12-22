using System;
using BackendConfiguration.Pn.Services.ControlRules;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>A control reminder is sent from 07:00 and not after 20:00 on its day, in the property's zone.</summary>
[TestFixture]
public class ControlReminderTimesTests
{
    private static readonly TimeZoneInfo Copenhagen = PropertyTimeZones.Resolve(null);

    /// <summary>A zone without summer time, so the test does not depend on the host's zone data.</summary>
    private static readonly TimeZoneInfo PlusFive =
        TimeZoneInfo.CreateCustomTimeZone("Test/PlusFive", TimeSpan.FromHours(5), "Test/PlusFive", "PlusFive");

    [TestCase("2027-01-14", "2027-01-14T06:00:00Z", "2027-01-14T19:00:00Z")] // winter, CET (+1)
    [TestCase("2027-07-14", "2027-07-14T05:00:00Z", "2027-07-14T18:00:00Z")] // summer, CEST (+2)
    [TestCase("2027-03-28", "2027-03-28T05:00:00Z", "2027-03-28T18:00:00Z")] // the spring-forward day
    [TestCase("2027-10-31", "2027-10-31T06:00:00Z", "2027-10-31T19:00:00Z")] // the fall-back day
    public void ControlReminderTimes_0700And2000_CopenhagenWinterAndSummer_OtherZone(string day, string send,
        string last)
    {
        var (sendAt, plannedStart) = ControlReminderTimes.For(DateOnly.Parse(day), Copenhagen);

        Assert.That((sendAt.Kind, plannedStart.Kind), Is.EqualTo((DateTimeKind.Utc, DateTimeKind.Utc)));
        Assert.That(sendAt, Is.EqualTo(DateTime.Parse(send).ToUniversalTime()));
        Assert.That(plannedStart, Is.EqualTo(DateTime.Parse(last).ToUniversalTime()));

        var (otherSend, otherLast) = ControlReminderTimes.For(DateOnly.Parse(day), PlusFive);
        Assert.That(otherSend, Is.EqualTo(DateOnly.Parse(day).ToDateTime(new TimeOnly(2, 0), DateTimeKind.Utc)));
        Assert.That(otherLast, Is.EqualTo(DateOnly.Parse(day).ToDateTime(new TimeOnly(15, 0), DateTimeKind.Utc)));
    }
}
