#nullable enable
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceSharedCalendar;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The shared calendar's answer is spec section 4's allow-list and nothing else (K4): serialised as the host
/// serialises every answer (Newtonsoft, camelCase), its property names are exactly the spec's at every level.
/// </summary>
[TestFixture]
public class SharedCalendarModelSchemaTests
{
    [Test]
    public void Answer_PropertyNames_AreTheAllowList()
    {
        var model = new SharedCalendarModel
        {
            Property = "Ejendom A",
            Sets = [new SharedCalendarSetModel { Key = 1, Name = "Miljøtilsyn" }],
            GeneratedAt = "2026-12-19T08:14:00Z",
            From = "2026-11-30",
            To = "2027-01-10",
            Entries =
            [
                new SharedCalendarEntryModel
                {
                    Date = "2026-12-03", Set = 1, Group = "Kontrolplan", Control = "Vandsystem", Place = "Stald 2",
                    State = SharedCalendarEntryModel.Done, DoneOn = "2026-12-03"
                }
            ]
        };

        var json = JObject.Parse(JsonConvert.SerializeObject(model,
            new JsonSerializerSettings { ContractResolver = new CamelCasePropertyNamesContractResolver() }));

        Assert.That(Names(json), Is.EqualTo(new[] { "property", "sets", "generatedAt", "from", "to", "entries" }));
        Assert.That(Names((JObject)json["sets"]![0]!), Is.EqualTo(new[] { "key", "name" }));
        Assert.That(Names((JObject)json["entries"]![0]!),
            Is.EqualTo(new[] { "date", "set", "group", "control", "place", "state", "doneOn" }));
        Assert.That(json.ToString(Formatting.None), Is.EqualTo(
            "{\"property\":\"Ejendom A\",\"sets\":[{\"key\":1,\"name\":\"Miljøtilsyn\"}]," +
            "\"generatedAt\":\"2026-12-19T08:14:00Z\",\"from\":\"2026-11-30\",\"to\":\"2027-01-10\"," +
            "\"entries\":[{\"date\":\"2026-12-03\",\"set\":1,\"group\":\"Kontrolplan\",\"control\":\"Vandsystem\"," +
            "\"place\":\"Stald 2\",\"state\":\"done\",\"doneOn\":\"2026-12-03\"}]}"));
    }

    [Test]
    public void Answer_States_AreTheSpecsThree() =>
        Assert.That(new[] { SharedCalendarEntryModel.Done, SharedCalendarEntryModel.Missed, SharedCalendarEntryModel.Upcoming },
            Is.EqualTo(new[] { "done", "missed", "upcoming" }));

    private static string[] Names(JObject json) => json.Properties().Select(x => x.Name).ToArray();
}
