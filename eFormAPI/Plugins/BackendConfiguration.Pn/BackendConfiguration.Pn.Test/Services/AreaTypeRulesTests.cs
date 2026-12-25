#nullable enable
using System.Collections.Generic;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The rules of the customer's area types (spec §1): the name key that makes "Fare stald" and "Farestald" one type,
/// the eight eBoard colours, and which default modules each kind of type may carry.
/// </summary>
[TestFixture]
public class AreaTypeRulesTests
{
    [TestCase("Fare stald", "farestald")]
    [TestCase("Farestald", "farestald")]
    [TestCase(" Fare-Stald ", "farestald")]
    [TestCase("FARE\tSTALD", "farestald")]
    [TestCase("fare_stald", "farestald")]
    [TestCase("Fare.Stald", "farestald")]
    [TestCase("Fare - _ . stald", "farestald")]
    public void NameKey_Cases(string name, string expected)
    {
        Assert.That(AreaTypeRules.NameKey(name), Is.EqualTo(expected));
    }

    private static IEnumerable<TestCaseData> AllowedDefaultsCases()
    {
        yield return new TestCaseData(PropertyLocationKind.Stable,
            new[] { LocationModule.Compliance, LocationModule.TailBite });
        yield return new TestCaseData(PropertyLocationKind.Room, new[] { LocationModule.Compliance });
        yield return new TestCaseData(PropertyLocationKind.Outdoor, new[] { LocationModule.Compliance });
    }

    [TestCaseSource(nameof(AllowedDefaultsCases))]
    public void AllowedDefaults_Cases(PropertyLocationKind kind, LocationModule[] expected)
    {
        Assert.That(AreaTypeRules.AllowedDefaults(kind), Is.EqualTo(expected));
    }

    [TestCase("#D04D4D", "#d04d4d")]
    [TestCase("#5ba8ff", "#5ba8ff")]
    [TestCase("", null)]
    [TestCase(null, null)]
    public void NormaliseColor_Cases(string? color, string? expected)
    {
        Assert.That(AreaTypeRules.NormaliseColor(color), Is.EqualTo(expected));
    }

    [TestCase("#000000")]
    [TestCase("red")]
    public void NormaliseColor_NotInPalette_ColorInvalid(string color)
    {
        var refusal = Assert.Throws<ComplianceRequestException>(() => AreaTypeRules.NormaliseColor(color))!;
        Assert.Multiple(() =>
        {
            Assert.That(refusal.StatusCode, Is.EqualTo(400));
            Assert.That(refusal.ErrorKeys, Is.EqualTo(new[] { AreaTypeErrors.ColorInvalid }));
        });
    }

    [Test]
    public void Palette_IsTheEightEBoardColours()
    {
        Assert.That(AreaTypeRules.Palette, Is.EqualTo(new[]
        {
            "#d04d4d", "#5ba8ff", "#fd9b6b", "#9588fd", "#fff286", "#e6cfff", "#ff88cf", "#bfd8ff"
        }));
    }

    [TestCase(PropertyLocationKind.Stable, true)]
    [TestCase(PropertyLocationKind.Room, true)]
    [TestCase(PropertyLocationKind.Outdoor, true)]
    [TestCase(PropertyLocationKind.PropertyRoot, false)]
    [TestCase((PropertyLocationKind)99, false)]
    public void IsTypeKind_Cases(PropertyLocationKind kind, bool expected)
    {
        Assert.That(AreaTypeRules.IsTypeKind(kind), Is.EqualTo(expected));
    }

    [Test]
    public void OfferedDefaults_AreComplianceAndTailBite()
    {
        Assert.That(AreaTypeRules.OfferedDefaults,
            Is.EqualTo(new[] { LocationModule.Compliance, LocationModule.TailBite }));
    }
}
