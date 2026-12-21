#nullable enable
using System;
using System.Collections.Generic;
using BackendConfiguration.Pn.Services.ComplianceReports;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class ControlLabelHistoryTests
{
    private static DateTime At(int month, int day, int hour = 0) => new(2026, month, day, hour, 0, 0, DateTimeKind.Utc);

    [Test]
    public void LabelAt_HighestVersionByEndOfDoneDay()
    {
        var versions = new List<(int, DateTime, string)>
        {
            (1, At(1, 5), "Temperatur"), (3, At(3, 10, 15), "Temperatur ved afgang"), (2, At(3, 1), "Temperatur ved ankomst"),
            (4, At(3, 11), "Efter")
        };

        // The same day as version 3 was written counts (the text in force at the end of the done day); the next day does not.
        Assert.That(ControlLabelHistory.LabelAt(versions, At(3, 10), "Nu"), Is.EqualTo("Temperatur ved afgang"));
        Assert.That(ControlLabelHistory.LabelAt(versions, At(3, 2), "Nu"), Is.EqualTo("Temperatur ved ankomst"));
        Assert.That(ControlLabelHistory.LabelAt(versions, At(3, 11), "Nu"), Is.EqualTo("Efter"));
    }

    [Test]
    public void LabelAt_NoneBefore_FallsBackToCurrent()
    {
        var versions = new List<(int, DateTime, string)> { (1, At(3, 1), "Ny") };

        Assert.That(ControlLabelHistory.LabelAt(versions, At(2, 20), "Nu"), Is.EqualTo("Nu"));
        Assert.That(ControlLabelHistory.LabelAt([], At(2, 20), "Nu"), Is.EqualTo("Nu"));
    }
}
