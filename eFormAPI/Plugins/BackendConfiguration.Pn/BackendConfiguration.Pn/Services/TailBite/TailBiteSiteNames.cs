// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.


#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.GrpcServices;

public static class TailBiteSiteNames
{
    /// <summary>
    /// The name the app shows for each site (the same resolver lookup as TailBiteGrpcService, which falls back to an empty
    /// name instead), so web and app agree; "#id" when unknown. One resolver call per distinct site.
    /// </summary>
    public static async Task<IReadOnlyDictionary<int, string>> DisplayNamesAsync(this IGrpcSiteResolver resolver, IEnumerable<int> siteIds)
    {
        var names = new Dictionary<int, string>();
        foreach (var id in siteIds.Distinct())
        {
            var name = await resolver.GetDisplayNameAsync(id);
            names[id] = string.IsNullOrEmpty(name) ? $"#{id}" : name;
        }
        return names;
    }
}
