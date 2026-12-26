#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.SharedAreas;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>The area a rule's follow-up is about (R4): its control's area.</summary>
internal static class ControlFollowUpArea
{
    /// <summary>
    /// The area of each control (by link id) that is still live and open on the property
    /// (<see cref="SharedAreaStore.LiveAndOpen(BackendConfigurationPnDbContext, int, Microting.EformBackendConfigurationBase.Infrastructure.Const.LocationModule?)"/>).
    /// A control on the property itself, or on an area closed or removed since, is not in it: its follow-up has no
    /// area, as before R4.
    /// </summary>
    public static async Task<IReadOnlyDictionary<int, int?>> OfAsync(BackendConfigurationPnDbContext db,
        int propertyId, IEnumerable<ControlTaskLink> links, CancellationToken ct)
    {
        var areaOf = links.Where(x => x.PropertyLocationId != null)
            .ToDictionary(x => x.Id, x => x.PropertyLocationId!.Value);
        if (areaOf.Count == 0)
        {
            return new Dictionary<int, int?>();
        }

        var ids = areaOf.Values.Distinct().ToList();
        var open = await SharedAreaStore.LiveAndOpen(db, propertyId).Where(x => ids.Contains(x.Id))
            .Select(x => x.Id).ToHashSetAsync(ct).ConfigureAwait(false);
        return areaOf.Where(x => open.Contains(x.Value)).ToDictionary(x => x.Key, x => (int?)x.Value);
    }
}
