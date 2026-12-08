#nullable enable
using System.Collections.Generic;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services.Adhoc;

/// <summary>The pure tree arithmetic behind the W11 move rules and folder paths.</summary>
[TestFixture]
public class AdhocFolderTreeTests
{
    // 1 Drift › 2 Stalde › 3 Stald 3;  1 › 4 Kontor;  5 Andet (top level, leaf)
    private static readonly IReadOnlyList<AdhocFolder> All =
    [
        new() { Id = 1, Name = "Drift" },
        new() { Id = 2, Name = "Stalde", ParentId = 1 },
        new() { Id = 3, Name = "Stald 3", ParentId = 2 },
        new() { Id = 4, Name = "Kontor", ParentId = 1 },
        new() { Id = 5, Name = "Andet" },
    ];

    [TestCase(1, 1)]
    [TestCase(2, 2)]
    [TestCase(3, 3)]
    [TestCase(4, 2)]
    [TestCase(5, 1)]
    public void Depth_CountsLevelsFromTheTop(int id, int expected) =>
        Assert.That(AdhocFolderTree.Depth(All, id), Is.EqualTo(expected));

    [TestCase(1, 3)]
    [TestCase(2, 2)]
    [TestCase(3, 1)]
    [TestCase(5, 1)]
    public void Height_IsOneForALeaf(int id, int expected) =>
        Assert.That(AdhocFolderTree.Height(All, id), Is.EqualTo(expected));

    [TestCase(1, 3, true)]
    [TestCase(2, 3, true)]
    [TestCase(1, 4, true)]
    [TestCase(3, 1, false)]
    [TestCase(1, 1, false)]
    [TestCase(5, 3, false)]
    public void IsDescendant_IsStrictlyBelow(int ancestorId, int id, bool expected) =>
        Assert.That(AdhocFolderTree.IsDescendant(All, ancestorId, id), Is.EqualTo(expected));

    [Test]
    public void Path_JoinsNamesWithTheMockupSeparator()
    {
        Assert.That(AdhocFolderTree.Path(All, 3), Is.EqualTo("Drift › Stalde › Stald 3"));
        Assert.That(AdhocFolderTree.Path(All, 5), Is.EqualTo("Andet"));
    }

    [Test]
    public void SubtreeIds_IsTheFolderAndItsDescendants() =>
        Assert.That(AdhocFolderTree.SubtreeIds(All, 1), Is.EquivalentTo(new[] { 1, 2, 4, 3 }));
}
