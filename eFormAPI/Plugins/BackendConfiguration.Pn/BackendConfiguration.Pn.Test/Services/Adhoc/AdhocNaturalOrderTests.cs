#nullable enable
using System.Linq;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services.Adhoc;

/// <summary>Natural name order for adhoc areas: numbers by value, text in Danish alphabet order.</summary>
[TestFixture]
public class AdhocNaturalOrderTests
{
    private static string[] Sorted(params string[] names) =>
        names.OrderBy(n => n, AdhocNaturalOrder.Instance).ToArray();

    [Test]
    public void Numbers_CompareByValue()
    {
        Assert.That(
            Sorted("Vær. 10 - Tante Roses værelse", "Vær. 2 - Kammerherrens værelse", "Vær. 19 - Herskabsstalden",
                "Vær. 1 - Baronens Værelse", "Vær. 9 - Arvildes værelse"),
            Is.EqualTo(new[]
            {
                "Vær. 1 - Baronens Værelse", "Vær. 2 - Kammerherrens værelse", "Vær. 9 - Arvildes værelse",
                "Vær. 10 - Tante Roses værelse", "Vær. 19 - Herskabsstalden",
            }));
    }

    [Test]
    public void NamesWithoutNumbers_StayAlphabetical_AndBeforeNumberedOnesWithSamePrefixRule()
    {
        Assert.That(
            Sorted("Vær. 2", "Atelier", "Vognporten", "Bibliotek", "Vær. 1"),
            Is.EqualTo(new[] { "Atelier", "Bibliotek", "Vognporten", "Vær. 1", "Vær. 2" }));
    }

    [Test]
    public void DanishLetters_SortAfterZ()
    {
        Assert.That(Sorted("Åen", "Ørnereden", "Zoo", "Ægget"), Is.EqualTo(new[] { "Zoo", "Ægget", "Ørnereden", "Åen" }));
    }

    [Test]
    public void Case_IsIgnored()
    {
        Assert.That(Sorted("salonen", "Restaurant", "Atelier"), Is.EqualTo(new[] { "Atelier", "Restaurant", "salonen" }));
    }

    [Test]
    public void ShorterPrefix_ComesFirst_AndLongNumbersWork()
    {
        Assert.That(Sorted("Stald 2a", "Stald 2", "Stald 100000000000000000000", "Stald 3"),
            Is.EqualTo(new[] { "Stald 2", "Stald 2a", "Stald 3", "Stald 100000000000000000000" }));
    }

    [Test]
    public void LeadingZeros_EqualInValue_TieBrokenDeterministically()
    {
        Assert.That(AdhocNaturalOrder.Instance.Compare("Rum 007", "Rum 7"), Is.Not.EqualTo(0));
        Assert.That(Sorted("Rum 8", "Rum 007", "Rum 10"), Is.EqualTo(new[] { "Rum 007", "Rum 8", "Rum 10" }));
    }

    [Test]
    public void Nulls_SortFirst()
    {
        Assert.That(AdhocNaturalOrder.Instance.Compare(null, "A"), Is.LessThan(0));
        Assert.That(AdhocNaturalOrder.Instance.Compare("A", null), Is.GreaterThan(0));
        Assert.That(AdhocNaturalOrder.Instance.Compare(null, null), Is.EqualTo(0));
    }
}
