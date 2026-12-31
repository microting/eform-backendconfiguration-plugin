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
        Assert.That(doc.PropertyName, Is.EqualTo("Ejendom A"));
        Assert.That(doc.SetName, Is.EqualTo("Miljøtilsyn"));
        Assert.That(doc.Chr, Is.EqualTo("12345"));
        Assert.That(doc.From, Is.EqualTo(new DateOnly(2026, 1, 1)));
        Assert.That(doc.To, Is.EqualTo(new DateOnly(2026, 12, 31)));
        Assert.That(doc.KeyFigures.Done, Is.EqualTo(1));
        Assert.That(doc.NotDone, Has.Count.EqualTo(1));
        Assert.That(doc.DeviationCount, Is.EqualTo(1));
        Assert.That(doc.Controls[0].Name, Is.EqualTo("Vandsystem"));
        Assert.That(doc.Controls[0].Rounds[0].Initials, Is.EqualTo("AB"));
        Assert.That(doc.Controls[0].Rounds[0].Done, Is.True);
    }

    /// <summary>The JSON the page reads: camelCase names, and the heading and period as plain strings.</summary>
    [Test]
    public void Serialised_CarriesTheNameChrAndPeriodTheTemplateReads()
    {
        var data = new ControlReportData("Miljøtilsyn", "Ejendom A", "12345", null, new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31), new ControlStatusNumbers(),
            [new ControlReportNotDone("Vandsystem", null, new DateTime(2026, 2, 1))],
            [new ControlReportControl(5, "Gruppe", null, "Vandsystem", [], [new ControlReportRound(1,
                new DateTime(2026, 1, 3), new DateTime(2026, 1, 4), true, "AB", new Dictionary<ControlReportRowKey, string>(),
                new HashSet<int>(), new Dictionary<int, int>(), null, null, new List<ComplianceReportImageModel>())])],
            [], []);
        var text = Newtonsoft.Json.JsonConvert.SerializeObject(
            new ControlReportPreviewModel { Documents = [ControlReportPreviewDocumentModel.FromData(21, data)] },
            new Newtonsoft.Json.JsonSerializerSettings
            {
                ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver()
            });
        // As the browser reads it: dates stay the strings on the wire.
        using var reader = new Newtonsoft.Json.JsonTextReader(new System.IO.StringReader(text))
            { DateParseHandling = Newtonsoft.Json.DateParseHandling.None };
        var json = Newtonsoft.Json.Linq.JObject.Load(reader);
        var doc = json["documents"]![0]!;
        Assert.That((string?)doc["propertyName"], Is.EqualTo("Ejendom A"));
        Assert.That((string?)doc["chr"], Is.EqualTo("12345"));
        // The host app's DateInterceptor turns "yyyy-MM-ddTHH:mm:ss" strings into Dates, so every date is plain "yyyy-MM-dd".
        const string day = @"^\d{4}-\d{2}-\d{2}$";
        Assert.That((string?)doc["from"], Does.Match(day).And.StartWith("2026-01-01"));
        Assert.That((string?)doc["to"], Does.Match(day).And.StartWith("2026-12-31"));
        Assert.That((string?)doc["notDone"]![0]!["date"], Does.Match(day));
        var round = doc["controls"]![0]!["rounds"]![0]!;
        Assert.That((string?)round["date"], Does.Match(day));
        Assert.That((string?)round["doneDate"], Does.Match(day));
    }
}
