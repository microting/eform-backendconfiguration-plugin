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
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>An open outbreak: its summing node, its rule and the rule's location.</summary>
internal sealed record OpenOutbreakRef(int Node, int RuleId, int RuleLocationId);

internal static class TailBiteOpenOutbreaks
{
    /// <summary>The property's open outbreaks, each with its rule and the rule's location (§5, §6.4).</summary>
    public static async Task<List<OpenOutbreakRef>> LoadAsync(BackendConfigurationPnDbContext db, int propertyId,
        CancellationToken ct = default)
    {
        var open = await db.TailBiteOutbreaks
            .Where(o => o.PropertyId == propertyId && o.ClosedAt == null && o.WorkflowState != Constants.WorkflowStates.Removed)
            .Join(db.TailBiteRules, o => o.RuleId, r => r.Id,
                (o, r) => new { o.PropertyLocationId, o.RuleId, RuleLocationId = r.PropertyLocationId })
            .ToListAsync(ct);
        return open.Select(x => new OpenOutbreakRef(x.PropertyLocationId, x.RuleId, x.RuleLocationId)).ToList();
    }

    /// <summary>The location itself, or a location under it, is the summing node of an open outbreak.</summary>
    public static bool AtOrUnder(EvaluationSnapshot snap, IEnumerable<OpenOutbreakRef> open, int locationId)
        => open.Any(o => OutbreakEvaluator.IsDescendantOrSelf(snap, o.Node, locationId));
}
