#nullable enable

namespace BackendConfiguration.Pn.Services.SharedAreas;

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// The tanks' part of turning the shared-areas switch on (spec §6): each live tank without a link gets a top-level
/// outdoor area of its name (<see cref="TankAreas.LinkAsync"/>). Nothing on the rule, its planning or cases is written.
/// </summary>
public sealed class TankSwitchStep(BackendConfigurationPnDbContext db) : ISharedAreasSwitchStep
{
    public async Task<(int Linked, int Created)> PreviewAsync(int propertyId, CancellationToken ct = default)
    {
        var plan = await TankAreas.PlanAsync(db, propertyId, ct).ConfigureAwait(false);
        return (plan.Count(x => x.Target is not null), plan.Count(x => x.Target is null));
    }

    public Task<(int Linked, int Created)> RunAsync(int propertyId, CancellationToken ct = default) =>
        TankAreas.LinkAsync(db, propertyId, ct);
}
