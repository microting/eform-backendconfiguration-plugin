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

using System;
using System.Collections.Generic;

/// <summary>A location of the tree as the pig rollup sees it.</summary>
internal sealed record TailBiteTreeNode(int Id, int? ParentId, bool Removed);

internal enum TailBitePigSource { Own, Sum }

/// <summary>A location's pig count and whether it is the location's own record or the sum of its children's counts.</summary>
internal sealed record TailBitePigCount(int Count, TailBitePigSource Source);

internal static class TailBitePigRollup
{
    public static IReadOnlyDictionary<int, TailBitePigCount?> Of(IEnumerable<TailBiteTreeNode> nodes, IReadOnlyDictionary<int, int> ownCounts)
        => throw new NotImplementedException();
}
