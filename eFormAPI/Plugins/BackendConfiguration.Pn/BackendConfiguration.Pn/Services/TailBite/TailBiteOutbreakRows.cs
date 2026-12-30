// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.


#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// One linked registration row of an outbreak. Init properties rather than a positional record: EF Core translates member
/// access on a member-init projection (so callers can order and filter on it), not on a constructor projection.
/// </summary>
public sealed record OutbreakRowJoin
{
    public required int OutbreakId { get; init; }
    public required TailBiteRegistrationLocation Row { get; init; }
    public required TailBiteRegistration Registration { get; init; }
}

internal static class TailBiteOutbreakRows
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The live link → row → registration join of the given outbreaks, cancelled registrations included.</summary>
    public static IQueryable<OutbreakRowJoin> Of(BackendConfigurationPnDbContext db, IReadOnlyCollection<int> outbreakIds)
        => from link in db.TailBiteOutbreakLinks.AsNoTracking()
           join row in db.TailBiteRegistrationLocations on link.RegistrationLocationId equals row.Id
           join reg in db.TailBiteRegistrations on row.RegistrationId equals reg.Id
           where outbreakIds.Contains(link.OutbreakId)
                 && link.WorkflowState != Removed && row.WorkflowState != Removed && reg.WorkflowState != Removed
           select new OutbreakRowJoin { OutbreakId = link.OutbreakId, Row = row, Registration = reg };
}
