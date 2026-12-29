#nullable enable
using System.Linq;
using BackendConfiguration.Pn.Services.ComplianceControlSets.LockedSets;
using BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>Every locked control set this release ships (the embedded Resources/ComplianceSets files).</summary>
[TestFixture]
public class LockedSetDefinitionTests
{
    private static LockedSetDefinition[] Shipped() => new EmbeddedLockedSetSource().Load().ToArray();

    [Test]
    public void TheShippedFiles_AreFound()
    {
        var miljoe = Shipped().Single(x => x.Key == "miljoetilsyn");
        Assert.Multiple(() =>
        {
            Assert.That(miljoe.Version, Is.EqualTo(2));
            Assert.That(miljoe.NameDa, Is.EqualTo("Miljøtilsyn"));
            Assert.That(miljoe.DescriptionDa, Is.EqualTo("Microtings kontrolprogram til miljøtilsyn"));
            Assert.That(miljoe.Templates, Has.Count.EqualTo(16));
            Assert.That(miljoe.Templates.Select(x => x.TemplateKey), Does.Contain("vandsystem"));
        });
    }

    [Test]
    public void EveryShippedSet_HasUniqueKeyAndPositiveVersion()
    {
        var sets = Shipped();
        Assert.That(sets.Select(x => x.Key), Is.Unique);
        Assert.That(sets.Select(x => x.Version), Has.All.GreaterThan(0));
    }

    [Test]
    public void EveryShippedSet_HasUniqueTemplateKeyAndAppliesTo()
    {
        foreach (var set in Shipped())
        {
            Assert.That(set.Templates.Select(x => (x.TemplateKey, x.AppliesTo)), Is.Unique, set.Key);
        }
    }

    [Test]
    public void EveryShippedSetEntry_NamesATemplateKeyShippedInResources()
    {
        var templateKeys = new EmbeddedLockedTemplateSource().Load().Select(x => x.Key).ToHashSet();
        foreach (var entry in Shipped().SelectMany(x => x.Templates.Select(t => (Set: x.Key, Entry: t))))
        {
            Assert.That(templateKeys, Does.Contain(entry.Entry.TemplateKey), entry.Set);
        }
    }
}
