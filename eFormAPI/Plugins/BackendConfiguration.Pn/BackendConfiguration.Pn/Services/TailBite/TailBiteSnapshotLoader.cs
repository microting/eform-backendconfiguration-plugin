// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

public interface ITailBiteSnapshotLoader
{
    Task<EvaluationSnapshot> LoadAsync(int propertyId, DateTime from, DateTime to); // rows with EffectiveAt in (from, to]
    Task<EvaluationSnapshot> LoadTreeAsync(int propertyId, CancellationToken ct = default); // locations + rules + open outbreaks, no rows
}

public class TailBiteSnapshotLoader(BackendConfigurationPnDbContext db) : ITailBiteSnapshotLoader
{
    public async Task<EvaluationSnapshot> LoadTreeAsync(int propertyId, CancellationToken ct = default)
    {
        var (locations, rules, open) = await LoadTreePartsAsync(propertyId, ct);
        return new EvaluationSnapshot(locations, rules, [], open);
    }

    public async Task<EvaluationSnapshot> LoadAsync(int propertyId, DateTime from, DateTime to)
    {
        var (locations, rules, open) = await LoadTreePartsAsync(propertyId);
        // A soft-deleted outbreak, or a soft-deleted link to a closed one, does not consume its rows.
        var closedRowIds = from link in db.TailBiteOutbreakLinks
                           join o in db.TailBiteOutbreaks on link.OutbreakId equals o.Id
                           where o.PropertyId == propertyId && o.ClosedAt != null && o.WorkflowState != Constants.WorkflowStates.Removed
                                 && link.WorkflowState != Constants.WorkflowStates.Removed
                           select link.RegistrationLocationId;
        // The counting rule of TailBiteCounting, except that cancelled rows are loaded and flagged for the evaluator.
        var rows = await (from row in db.TailBiteRegistrationLocations
                          join reg in db.TailBiteRegistrations on row.RegistrationId equals reg.Id
                          where reg.PropertyId == propertyId && reg.EffectiveAt > @from && reg.EffectiveAt <= to
                                && reg.WorkflowState != Constants.WorkflowStates.Removed
                                && row.WorkflowState != Constants.WorkflowStates.Removed && !row.CountUnknown
                          select new EvalRow(row.Id, row.PropertyLocationId, reg.EffectiveAt, row.MinorCount, row.SevereCount,
                              reg.CancelledAt != null,
                              closedRowIds.Contains(row.Id)))
                         .ToListAsync();
        return new EvaluationSnapshot(locations, rules, rows, open);
    }

    private async Task<(Dictionary<int, EvalLocation>, List<EvalRule>, List<EvalOpenOutbreak>)> LoadTreePartsAsync(int propertyId,
        CancellationToken ct = default)
    {
        var locations = await TailBiteAreas.Query(db).Where(l => l.PropertyId == propertyId)
            .Select(l => new EvalLocation(l.Id, l.ParentId)).ToDictionaryAsync(l => l.Id, ct);
        var locIds = locations.Keys.ToList();
        var rules = await db.TailBiteRules
            .Where(r => locIds.Contains(r.PropertyLocationId) && r.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(r => new EvalRule(r.Id, r.Version, r.PropertyLocationId, r.MinBittenPigs, r.MinSevere, r.WindowDays, r.CountDepth))
            .ToListAsync(ct);
        var open = await db.TailBiteOutbreaks
            .Where(o => o.PropertyId == propertyId && o.ClosedAt == null && o.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(o => new EvalOpenOutbreak(o.Id, o.PropertyLocationId)).ToListAsync(ct);
        return (locations, rules, open);
    }
}
