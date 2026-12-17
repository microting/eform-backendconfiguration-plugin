#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// The SDK forms that belong to compliance templates, which the plugin's own form lists leave out. Read whatever
/// the switch says: a tenant that turned the module off keeps its template forms out of the lists, and a tenant
/// that never had it has no rows, so its lists are unchanged.
/// </summary>
internal static class ControlTemplateCheckLists
{
    /// <summary>
    /// Every CheckListId in ControlTemplates, in any state (removed rows too); empty when the table is empty.
    /// <c>0</c>, a template being created, is no form and is left out. One query on IX_ControlTemplates_CheckListId.
    /// </summary>
    internal static async Task<HashSet<int>> ReadAsync(BackendConfigurationPnDbContext pnDb, CancellationToken ct) =>
        (await pnDb.ControlTemplates.AsNoTracking()
            .Where(x => x.CheckListId != 0)
            .Select(x => x.CheckListId)
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false))
        .ToHashSet();
}
