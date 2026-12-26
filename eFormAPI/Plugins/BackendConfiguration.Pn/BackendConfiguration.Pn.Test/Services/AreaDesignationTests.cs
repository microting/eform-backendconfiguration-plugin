#nullable enable
using BackendConfiguration.Pn.Services.SharedAreas;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>The "Betegnelse" helper (E1): the same cases as the Angular area-name-suggestion.spec.ts.</summary>
[TestFixture]
public class AreaDesignationTests
{
    [Test]
    public void NoAreaOfTheType_NoDesignation()
    {
        Assert.That(AreaDesignation.Suggest("Farestald", ["Stald 1"], propertyHasType: false), Is.EqualTo(""));
        Assert.That(AreaDesignation.Suggest("Farestald", [], propertyHasType: false), Is.EqualTo(""));
    }

    [Test]
    public void LowestFreeFromTwo()
    {
        Assert.That(AreaDesignation.Suggest("Farestald", ["Farestald", "Farestald 3"], propertyHasType: true),
            Is.EqualTo("2"));
    }

    [Test]
    public void AreaOfTheTypeElsewhere_StartsAtTwo()
    {
        Assert.That(AreaDesignation.Suggest("Farestald", ["Stald 2"], propertyHasType: true), Is.EqualTo("2"));
    }

    [Test]
    public void UntypedSiblingWithTheBareName_StartsAtTwo()
    {
        Assert.That(AreaDesignation.Suggest("Farestald", [" FARESTALD"], propertyHasType: false), Is.EqualTo("2"));
    }

    [TestCase("farestald 2 ")]
    [TestCase("Farestald-2")]
    [TestCase("Farestald_2")]
    [TestCase("Farestald2")]
    public void TakenUnderTheNameKey(string sibling)
    {
        Assert.That(AreaDesignation.Suggest("Farestald", ["Farestald", sibling], propertyHasType: true),
            Is.EqualTo("3"));
    }

    [TestCase("Slagtesvin", "2", "Slagtesvin 2")]
    [TestCase(" Slagtesvin ", " 3 ", "Slagtesvin 3")]
    [TestCase("Slagtesvin", "", "Slagtesvin")]
    [TestCase("Slagtesvin", "  ", "Slagtesvin")]
    public void WithDesignation_Cases(string type, string designation, string expected)
    {
        Assert.That(AreaDesignation.WithDesignation(type, designation), Is.EqualTo(expected));
    }
}
