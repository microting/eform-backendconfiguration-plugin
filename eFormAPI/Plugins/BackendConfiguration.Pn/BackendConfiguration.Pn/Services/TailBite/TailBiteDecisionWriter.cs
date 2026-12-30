// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

public interface ITailBiteDecisionWriter
{
    // returns (outbreakId, opened) per decision, in order
    Task<IReadOnlyList<(int OutbreakId, bool Opened)>> ApplyAsync(int propertyId, int openedByRegistrationId, IReadOnlyList<EvalDecision> decisions);
}

public class TailBiteDecisionWriter(BackendConfigurationPnDbContext db) : ITailBiteDecisionWriter
{
    public async Task<IReadOnlyList<(int OutbreakId, bool Opened)>> ApplyAsync(int propertyId, int openedByRegistrationId, IReadOnlyList<EvalDecision> decisions)
    {
        var result = new List<(int OutbreakId, bool Opened)>();
        foreach (var d in decisions)
        {
            switch (d)
            {
                case JoinOutbreak j:
                    await LinkAsync(j.OutbreakId, j.RowIds, skipExisting: true);
                    result.Add((j.OutbreakId, false));
                    break;
                case OpenNewOutbreak o:
                    var outbreak = new TailBiteOutbreak { PropertyId = propertyId, PropertyLocationId = o.SummingLocationId, RuleId = o.RuleId,
                        RuleVersion = o.RuleVersion, OpenedAt = o.OpenedAt, OpenedByRegistrationId = openedByRegistrationId };
                    await outbreak.Create(db);
                    await LinkAsync(outbreak.Id, o.RowIds, skipExisting: false);
                    result.Add((outbreak.Id, true));
                    break;
            }
        }
        return result;
    }

    private async Task LinkAsync(int outbreakId, IEnumerable<int> rowIds, bool skipExisting)
    {
        var existing = skipExisting
            ? await db.TailBiteOutbreakLinks.Where(k => k.OutbreakId == outbreakId).Select(k => k.RegistrationLocationId).ToListAsync()
            : [];
        foreach (var rowId in rowIds.Except(existing))
            await new TailBiteOutbreakLink { OutbreakId = outbreakId, RegistrationLocationId = rowId }.Create(db);
    }
}
