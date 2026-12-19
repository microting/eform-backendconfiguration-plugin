using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class ControlNamesTests
{
    private static readonly IReadOnlyList<(int LanguageId, string Name)> Template =
        [(1, "Gyllebeholder"), (2, "Slurry tank"), (3, "Güllebehälter")];

    [Test]
    public void Names_PropertyLevel_IsTemplateName()
    {
        var names = ControlNames.Build(Template, null);

        Assert.That(names.Select(x => (x.LanguageId, x.Name)), Is.EqualTo(Template));
    }

    [Test]
    public void Names_Place_AddsEnDashAndPlace()
    {
        var names = ControlNames.Build(Template, "Tank 1");

        Assert.That(names.Select(x => x.Name),
            Is.EqualTo(new[] { "Gyllebeholder – Tank 1", "Slurry tank – Tank 1", "Güllebehälter – Tank 1" }));
        Assert.That(names.Select(x => x.LanguageId), Is.EqualTo(new[] { 1, 2, 3 }));
    }

    [Test]
    public void Names_LongPlaceName_FitIn250_PlaceKept()
    {
        var place = "Stald " + new string('p', 150);
        IReadOnlyList<(int LanguageId, string Name)> longTemplate =
            [(1, new string('d', 200)), (2, new string('e', 120)), (3, "Kort")];

        var names = ControlNames.Build(longTemplate, place);

        Assert.Multiple(() =>
        {
            foreach (var name in names)
            {
                Assert.That(name.Name, Has.Length.LessThanOrEqualTo(250), $"language {name.LanguageId}");
                Assert.That(name.Name, Does.EndWith(" – " + place), $"language {name.LanguageId}");
            }

            Assert.That(names[0].Name, Has.Length.EqualTo(250));
            Assert.That(names[0].Name, Does.StartWith(new string('d', 10)));
            Assert.That(names[0].Name, Does.Contain("… – "), "the template part is shortened with an ellipsis");
            Assert.That(names[1].Name, Has.Length.EqualTo(250));
            Assert.That(names[1].Name, Does.Contain("… – "));
            Assert.That(names[2].Name, Is.EqualTo("Kort – " + place), "a name that fits is not shortened");
        });
    }

    [Test]
    public void Names_Suffix_AddsEgnePunkter()
    {
        var atPlace = ControlNames.Build(Template, "Tank 1", "egne punkter");
        var atProperty = ControlNames.Build(Template, null, "egne punkter");

        Assert.That(atPlace[0].Name, Is.EqualTo("Gyllebeholder – Tank 1 – egne punkter"));
        Assert.That(atProperty[0].Name, Is.EqualTo("Gyllebeholder – egne punkter"));

        var longName = ControlNames.Build([(1, new string('d', 300))], "Tank 1", "egne punkter")[0].Name;
        Assert.That(longName, Has.Length.EqualTo(250));
        Assert.That(longName, Does.EndWith("… – Tank 1 – egne punkter"));
    }
}
