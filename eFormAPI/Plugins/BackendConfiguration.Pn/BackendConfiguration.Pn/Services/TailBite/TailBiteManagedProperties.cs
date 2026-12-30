// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.


#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>The properties a site sees in the cross-property reports: those where it is a tail-bite manager and tail biting is enabled.</summary>
internal static class TailBiteManagedProperties
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>Their ids in ascending order, narrowed to <paramref name="propertyId"/> when given. The manager test is TailBiteAccess.IsManagerAsync's: an active PropertyWorker row with TailBiteManager.</summary>
    public static Task<List<int>> EnabledAsync(BackendConfigurationPnDbContext db, int siteId, int? propertyId = null) =>
        db.TailBiteProperties.AsNoTracking()
            .Where(t => t.Enabled && (propertyId == null || t.PropertyId == propertyId))
            .Where(t => db.PropertyWorkers.Any(pw => pw.PropertyId == t.PropertyId && pw.WorkerId == siteId
                                                     && pw.TailBiteManager && pw.WorkflowState != Removed))
            .Select(t => t.PropertyId).Distinct().OrderBy(id => id)
            .ToListAsync();
}
