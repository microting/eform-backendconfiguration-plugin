#nullable enable
using System.Collections.Generic;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The tree arithmetic behind "three folder levels" (roadmap S2): a folder's depth, the levels below it, and its
/// subfolders, over a parent map of live folders.
/// </summary>
[TestFixture]
public class ComplianceFolderTreeTests
{
    // 1 › 2 › 3, 1 › 4, 5 (top), 6 under a removed folder 99 (shown at the top), 7 › 8 › 7 (a loop).
    private static readonly Dictionary<int, int?> Parents = new()
    {
        [1] = null, [2] = 1, [3] = 2, [4] = 1, [5] = null, [6] = 99, [7] = 8, [8] = 7
    };

    [TestCase(1, 0)]
    [TestCase(2, 1)]
    [TestCase(3, 2)]
    [TestCase(5, 0)]
    [TestCase(6, 0)]
    [TestCase(404, 0)]
    public void DepthOf_CountsLiveAncestors(int folderId, int depth) =>
        Assert.That(ComplianceFolderService.DepthOf(folderId, Parents), Is.EqualTo(depth));

    [TestCase(1, 2)]
    [TestCase(2, 1)]
    [TestCase(3, 0)]
    [TestCase(5, 0)]
    public void HeightOf_CountsTheLevelsBelow(int folderId, int height) =>
        Assert.That(ComplianceFolderService.HeightOf(folderId, Parents), Is.EqualTo(height));

    [Test]
    public void DescendantsOf_ListsEverySubfolder_NearestFirst_AndEndsOnALoop()
    {
        Assert.That(ComplianceFolderService.DescendantsOf(1, Parents), Is.EqualTo(new[] { 2, 4, 3 }));
        Assert.That(ComplianceFolderService.DescendantsOf(5, Parents), Is.Empty);
        Assert.That(ComplianceFolderService.DescendantsOf(7, Parents), Is.EqualTo(new[] { 8 }));
    }

    [Test]
    public void MaxDepth_IsThreeLevels() => Assert.That(ComplianceFolderService.MaxDepth, Is.EqualTo(2));
}
