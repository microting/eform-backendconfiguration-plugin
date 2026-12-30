// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.eFormApi.BasePn.Abstractions;

public class ChemicalNameDirectory(BaseDbContext baseDbContext, IEFormCoreService coreHelper) : IChemicalNameDirectory
{
    public async Task<IReadOnlyDictionary<int, string>> UserNamesAsync(IEnumerable<int> userIds)
    {
        var ids = userIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<int, string>();
        }

        var users = await baseDbContext.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.FirstName, u.LastName })
            .ToListAsync().ConfigureAwait(false);
        return users.ToDictionary(u => u.Id, u => $"{u.FirstName} {u.LastName}".Trim());
    }

    public async Task<IReadOnlyDictionary<int, string>> WorkerNamesAsync(IEnumerable<int> sdkSiteIds)
    {
        var ids = sdkSiteIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<int, string>();
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContext = core.DbContextHelper.GetDbContext();
        var sites = await sdkDbContext.Sites.AsNoTracking()
            .Where(s => ids.Contains(s.Id))
            .Select(s => new { s.Id, s.Name })
            .ToListAsync().ConfigureAwait(false);
        return sites.ToDictionary(s => s.Id, s => s.Name ?? string.Empty);
    }
}
