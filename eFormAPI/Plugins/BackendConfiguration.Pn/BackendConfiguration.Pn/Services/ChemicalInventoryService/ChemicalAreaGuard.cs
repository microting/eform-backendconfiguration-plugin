#nullable enable

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>What Kemi still points at on the shared areas (R15 spec §5), beside Halebid's guard.</summary>
public interface IChemicalAreaGuard
{
    /// <summary>True while any of the areas has an open placement.</summary>
    Task<bool> InUseAsync(IReadOnlyCollection<int> areaIds, CancellationToken ct = default);

    /// <summary>Before the stored <paramref name="subtree"/> is deleted: removes the Kemi details rows of its areas.</summary>
    Task PrepareDeleteAsync(IReadOnlyCollection<int> subtree, int userId, CancellationToken ct = default);
}

public sealed class ChemicalAreaGuard(BackendConfigurationPnDbContext db) : IChemicalAreaGuard
{
    private const string Removed = Constants.WorkflowStates.Removed;

    public Task<bool> InUseAsync(IReadOnlyCollection<int> areaIds, CancellationToken ct = default)
    {
        if (areaIds.Count == 0)
        {
            return Task.FromResult(false);
        }

        var ids = areaIds.ToList();
        return db.ChemicalPlacements.AnyAsync(p => ids.Contains(p.PropertyLocationId) && p.RemovedAt == null
                                                   && p.WorkflowState != Removed, ct);
    }

    public async Task PrepareDeleteAsync(IReadOnlyCollection<int> subtree, int userId, CancellationToken ct = default)
    {
        foreach (var areaId in subtree)
        {
            await ChemicalPlaces.RemoveAsync(db, areaId, userId, ct).ConfigureAwait(false);
        }
    }
}
