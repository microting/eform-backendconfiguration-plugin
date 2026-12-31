#nullable enable
using System;
using System.Collections.Generic;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>The live preview of "Rapporter" is the report's own data, mapped per property without a database.</summary>
[TestFixture]
public class ControlReportPreviewTests
{
    [Test]
    public void FromData_KeepsTheRoundsInitialsAndCounts()
    {
        var round = new ControlReportRound(1, new DateTime(2026, 1, 3), new DateTime(2026, 1, 4), true, "AB",
            new Dictionary<ControlReportRowKey, string>(), new HashSet<int>(), new Dictionary<int, int>(), null, null,
            new List<ComplianceReportImageModel>());
        var data = new ControlReportData("Miljøtilsyn", "Ejendom A", "12345", null, new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31), new ControlStatusNumbers { Done = 1, Due = 2, NotDone = 1 },
            [new ControlReportNotDone("Vandsystem", "Stald", new DateTime(2026, 2, 1))],
            [new ControlReportControl(5, "Gruppe", "Stald", "Vandsystem", [], [round])],
            [new ControlReportDeviation(new DateTime(2026, 1, 3), "Vandsystem", "Felt", null, null, true)], []);

        var doc = ControlReportPreviewDocumentModel.FromData(21, data);

        Assert.That(doc.PropertyId, Is.EqualTo(21));
        Assert.That(doc.Chr, Is.EqualTo("12345"));
        Assert.That(doc.KeyFigures.Done, Is.EqualTo(1));
        Assert.That(doc.NotDone, Has.Count.EqualTo(1));
        Assert.That(doc.DeviationCount, Is.EqualTo(1));
        Assert.That(doc.Controls[0].Name, Is.EqualTo("Vandsystem"));
        Assert.That(doc.Controls[0].Rounds[0].Initials, Is.EqualTo("AB"));
        Assert.That(doc.Controls[0].Rounds[0].Done, Is.True);
    }
}
