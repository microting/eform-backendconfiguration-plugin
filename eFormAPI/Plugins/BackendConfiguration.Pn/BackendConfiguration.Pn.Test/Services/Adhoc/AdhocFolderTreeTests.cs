#nullable enable
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services.Adhoc;

/// <summary>The pure tree arithmetic behind the W11 move rules and folder paths.</summary>
[TestFixture]
public class AdhocFolderTreeTests
{
    // 1 Drift › 2 Stalde › 3 Stald 3;  1 › 4 Kontor;  5 Andet (top level, leaf)
    private static readonly AdhocFolderTree All = new(new List<AdhocFolder>
    {
        new() { Id = 1, Name = "Drift" },
        new() { Id = 2, Name = "Stalde", ParentId = 1 },
        new() { Id = 3, Name = "Stald 3", ParentId = 2 },
        new() { Id = 4, Name = "Kontor", ParentId = 1 },
        new() { Id = 5, Name = "Andet" },
    });

    // Corrupt data: 10 → 11 → 12 → 10, with 13 below 12.
    private static readonly AdhocFolderTree Cyclic = new(new List<AdhocFolder>
    {
        new() { Id = 10, Name = "A", ParentId = 12 },
        new() { Id = 11, Name = "B", ParentId = 10 },
        new() { Id = 12, Name = "C", ParentId = 11 },
        new() { Id = 13, Name = "D", ParentId = 12 },
    });

    [TestCase(1, 1)]
    [TestCase(2, 2)]
    [TestCase(3, 3)]
    [TestCase(4, 2)]
    [TestCase(5, 1)]
    public void Depth_CountsLevelsFromTheTop(int id, int expected) =>
        Assert.That(All.Depth(id), Is.EqualTo(expected));

    [TestCase(1, 3)]
    [TestCase(2, 2)]
    [TestCase(3, 1)]
    [TestCase(5, 1)]
    public void Height_IsOneForALeaf(int id, int expected) =>
        Assert.That(All.Height(id), Is.EqualTo(expected));

    [TestCase(1, 3, true)]
    [TestCase(2, 3, true)]
    [TestCase(1, 4, true)]
    [TestCase(3, 1, false)]
    [TestCase(1, 1, false)]
    [TestCase(5, 3, false)]
    public void IsDescendant_IsStrictlyBelow(int ancestorId, int id, bool expected) =>
        Assert.That(All.IsDescendant(ancestorId, id), Is.EqualTo(expected));

    [Test]
    public void Path_JoinsNamesWithTheMockupSeparator()
    {
        Assert.That(All.Path(3), Is.EqualTo("Drift › Stalde › Stald 3"));
        Assert.That(All.Path(5), Is.EqualTo("Andet"));
    }

    [Test]
    public void SubtreeIds_IsTheFolderAndItsDescendants() =>
        Assert.That(All.SubtreeIds(1), Is.EquivalentTo(new[] { 1, 2, 4, 3 }));

    [Test]
    public void ChildrenOfNull_IsTheTopLevel() =>
        Assert.That(All.ChildrenOf(null).Select(f => f.Id), Is.EquivalentTo(new[] { 1, 5 }));

    [Test]
    public void ACycle_EndsEveryWalk()
    {
        Assert.That(Cyclic.SubtreeIds(10), Is.EquivalentTo(new[] { 10, 11, 12, 13 }));
        Assert.That(Cyclic.Height(10), Is.EqualTo(4));
        Assert.That(Cyclic.Depth(10), Is.EqualTo(3));
        Assert.That(Cyclic.IsDescendant(10, 12), Is.True);
        Assert.That(Cyclic.Path(13), Is.EqualTo("A › B › C › D"));
    }
}
