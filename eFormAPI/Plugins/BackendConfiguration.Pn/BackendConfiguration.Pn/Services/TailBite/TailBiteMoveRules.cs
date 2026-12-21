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

/// <summary>The refusals of a Halebid move that the tree, its rules and its open outbreaks decide.</summary>
internal static class TailBiteMoveRules
{
    /// <summary>Throws when <paramref name="locationId"/> may not move under <paramref name="newParentId"/>.</summary>
    public static void Check(EvaluationSnapshot snap, IReadOnlyCollection<OpenOutbreakRef> open, int locationId, int newParentId)
    {
        if (OutbreakEvaluator.IsDescendantOrSelf(snap, newParentId, locationId))
            throw new TailBiteValidationException("A location cannot be moved under itself.");
        // §5/§6.4: refused when moving an open node or an ancestor of one, moving out of an open subtree, or into one.
        if (TailBiteOpenOutbreaks.AtOrUnder(snap, open, locationId)
            || open.Any(o => OutbreakEvaluator.IsDescendantOrSelf(snap, locationId, o.Node) || OutbreakEvaluator.IsDescendantOrSelf(snap, newParentId, o.Node)))
            throw new TailBiteConflictException("A location with an open outbreak, or inside one, cannot be moved. Close the outbreak first.");
        // §5: a rule never sums above its own node, so a move that deepens the subtree must leave every rule in it deep enough.
        var depthChange = OutbreakEvaluator.Depth(snap, newParentId) + 1 - OutbreakEvaluator.Depth(snap, locationId);
        if (depthChange > 0 && snap.Rules.Any(r => OutbreakEvaluator.IsDescendantOrSelf(snap, r.LocationId, locationId)
                && r.CountDepth < OutbreakEvaluator.Depth(snap, r.LocationId) + depthChange))
            throw new TailBiteConflictException(
                "A rule under this location would sum above its own location after the move. Raise the rule's count depth first.");
    }
}
