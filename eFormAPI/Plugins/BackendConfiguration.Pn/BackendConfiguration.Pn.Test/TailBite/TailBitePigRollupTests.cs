#nullable enable
using System.Collections.Generic;
using BackendConfiguration.Pn.Services.TailBite;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.TailBite;

/// <summary>The server port of the browser's buildTreeRows pig counts (tail-bite-tree.ts); same tree as its spec.</summary>
[TestFixture]
public class TailBitePigRollupTests
{
    // 1 Ejendom > 2 Stald A > 3 Sektion 4 > 4 Sti 9, 5 Sti 10 ; 1 > 6 Stald B ; 1 > 7 Gammel stald (removed) > 8 Sti 1
    private static readonly TailBiteTreeNode[] Tree =
    [
        new(1, null, false), new(2, 1, false), new(3, 2, false), new(4, 3, false), new(5, 3, false),
        new(6, 1, false), new(7, 1, true), new(8, 7, false)
    ];

    private static TailBitePigCount Own(int n) => new(n, TailBitePigSource.Own);
    private static TailBitePigCount Sum(int n) => new(n, TailBitePigSource.Sum);

    [Test]
    public void MatchesTheBrowserSpec_OwnWinsOverChildren_SumWithoutOwn_NullWithoutAny()
    {
        var rollup = TailBitePigRollup.Of(Tree, new Dictionary<int, int> { [4] = 30, [5] = 25, [2] = 400 });

        Assert.That(rollup[3], Is.EqualTo(Sum(55)));
        Assert.That(rollup[2], Is.EqualTo(Own(400)), "the barn's own count wins over its section's 55");
        Assert.That(rollup[1], Is.EqualTo(Sum(400)), "the property sums the barn's effective count, not the pens below it");
        Assert.That(rollup[4], Is.EqualTo(Own(30)));
        Assert.That(rollup[5], Is.EqualTo(Own(25)));
        Assert.That(rollup[6], Is.Null);
    }

    [Test]
    public void OwnZero_IsAnOwnCount()
    {
        var rollup = TailBitePigRollup.Of(Tree, new Dictionary<int, int> { [3] = 0, [4] = 30 });
        Assert.That(rollup[3], Is.EqualTo(Own(0)));
        Assert.That(rollup[2], Is.EqualTo(Sum(0)));
    }

    [Test]
    public void NoCountsAnywhere_EveryLocationIsNull()
    {
        var rollup = TailBitePigRollup.Of(Tree, new Dictionary<int, int>());
        Assert.That(rollup.Keys, Is.EquivalentTo(new[] { 1, 2, 3, 4, 5, 6, 8 }));
        Assert.That(rollup.Values, Is.All.Null);
    }

    [Test]
    public void RemovedNodes_AreLeftOut_AndTheirCountsNeverReachAParent()
    {
        var rollup = TailBitePigRollup.Of(Tree, new Dictionary<int, int> { [7] = 100, [8] = 20, [6] = 5 });

        Assert.That(rollup, Does.Not.ContainKey(7));
        Assert.That(rollup[1], Is.EqualTo(Sum(5)), "neither the removed barn's own count nor the pen below it is summed");
        // As in the browser: a live node under a removed parent stands on its own, like a root.
        Assert.That(rollup[8], Is.EqualTo(Own(20)));
    }

    [Test]
    public void CountForAnUnknownOrRemovedLocation_IsIgnored()
    {
        var rollup = TailBitePigRollup.Of(Tree, new Dictionary<int, int> { [999] = 7 });
        Assert.That(rollup, Does.Not.ContainKey(999));
        Assert.That(rollup[1], Is.Null);
    }
}
