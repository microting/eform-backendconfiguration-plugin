/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System.Collections.Generic;
using System.Linq;

/// <summary>A location of the tree as the pig rollup sees it.</summary>
internal sealed record TailBiteTreeNode(int Id, int? ParentId, bool Removed);

internal enum TailBitePigSource { Own, Sum }

/// <summary>A location's pig count: its own current record, or the sum of its children's counts.</summary>
internal sealed record TailBitePigCount(int Count, TailBitePigSource Source);

/// <summary>
/// The pig count of every live location, exactly as the browser's buildTreeRows (tail-bite-tree.ts) computes it: a
/// location's own count stands for everything below it; without one, its children's counts add up; with neither it is null.
/// </summary>
internal static class TailBitePigRollup
{
    /// <param name="nodes">The property's locations, removed ones included (they are left out, and their counts never reach a parent).</param>
    /// <param name="ownCounts">Location id → the pig count of its current occupancy record.</param>
    /// <returns>Every live location reachable from a root; a live location under a removed parent counts as a root.</returns>
    public static IReadOnlyDictionary<int, TailBitePigCount?> Of(IEnumerable<TailBiteTreeNode> nodes, IReadOnlyDictionary<int, int> ownCounts)
    {
        var live = nodes.Where(n => !n.Removed).ToList();
        var liveIds = live.Select(n => n.Id).ToHashSet();
        var children = live.ToLookup(n => n.ParentId);
        var result = new Dictionary<int, TailBitePigCount?>();

        TailBitePigCount? Visit(int id)
        {
            var childCounts = children[id].Select(c => Visit(c.Id)).OfType<TailBitePigCount>().ToList();
            TailBitePigCount? count = null;
            if (ownCounts.TryGetValue(id, out var own)) count = new(own, TailBitePigSource.Own);
            else if (childCounts.Count > 0) count = new(childCounts.Sum(c => c.Count), TailBitePigSource.Sum);
            result[id] = count;
            return count;
        }

        foreach (var root in live.Where(n => n.ParentId is null || !liveIds.Contains(n.ParentId.Value)))
            Visit(root.Id);
        return result;
    }
}
