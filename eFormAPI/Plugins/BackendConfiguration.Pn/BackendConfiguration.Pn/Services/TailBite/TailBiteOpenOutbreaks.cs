// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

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
