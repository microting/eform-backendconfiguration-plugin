#nullable enable
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>R9: a worker's initials, and the numbered variant when they are taken.</summary>
[TestFixture]
public class WorkerInitialsTests
{
    [TestCase("Mette", "Lund", "MLU")]
    [TestCase("mette", "lund", "MLU")]
    [TestCase("Søren", "Ærø", "SÆR")]
    [TestCase("Åse", "Østergård", "ÅØS")]
    [TestCase("Anne-Marie", "Holm-Nielsen", "AHO")]
    [TestCase("  Bo ", " Li", "BLI")]
    [TestCase("Bo", "L", "BLO")]
    [TestCase("", "Hansen", "HAN")]
    [TestCase("Bo", "", "BOX")]
    [TestCase("", "", "XXX")]
    public void Base(string first, string last, string expected) =>
        Assert.That(WorkerInitials.Base(first, last), Is.EqualTo(expected));

    [Test]
    public void Next_Free_IsTheBase() =>
        Assert.That(WorkerInitials.Next("Mette", "Lund", new HashSet<string>()), Is.EqualTo("MLU"));

    [Test]
    public void Next_Taken_ReplacesTheThirdCharacterWithTheLowestFreeNumber() =>
        Assert.That(WorkerInitials.Next("Mette", "Lund", new HashSet<string> { "MLU", "ML2" }), Is.EqualTo("ML3"));

    [Test]
    public void Next_TwoToNineTaken_UsesTwoDigits()
    {
        var taken = new HashSet<string>(new[] { "MLU" }.Concat(Enumerable.Range(2, 8).Select(n => $"ML{n}")));
        Assert.That(WorkerInitials.Next("Mette", "Lund", taken), Is.EqualTo("M10"));
    }

    [Test]
    public void Next_AllTaken_IsNull()
    {
        var taken = new HashSet<string>(new[] { "MLU" }.Concat(Enumerable.Range(2, 8).Select(n => $"ML{n}"))
            .Concat(Enumerable.Range(10, 90).Select(n => $"M{n}")));
        Assert.That(WorkerInitials.Next("Mette", "Lund", taken), Is.Null);
    }

    [Test]
    public void TakenSet_IgnoresEmptyAndCase() =>
        Assert.That(WorkerInitials.TakenSet(["mlu", null, ""]), Is.EquivalentTo(new[] { "MLU" }));
}
