#nullable enable

namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Threading;
using System.Threading.Tasks;
using ComplianceLocations;
using ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using TailBite;

/// <summary>
/// The database part of every write on a property's areas, for "Områder" and for Kemi's own place writes (R15): inside
/// Halebid's property lock where Halebid was set up, else one transaction. Both may run <c>work</c> again on a
/// transient failure, on a clean change tracker, so <c>work</c> must load and check everything it writes. The lock's
/// own refusals answer as the screen's: a commit that may or may not have landed is a 409 that asks for a refresh, and
/// a Halebid setup removed meanwhile is the location not found.
/// </summary>
public sealed class SharedAreaWriter(BackendConfigurationPnDbContext db, ITailBitePropertyLock tailBiteLock)
{
    public async Task<T> RunAsync<T>(int propertyId, Func<Task<T>> work, CancellationToken ct = default)
    {
        if (await db.TailBiteProperties.AnyAsync(x => x.PropertyId == propertyId, ct).ConfigureAwait(false))
        {
            try
            {
                return await tailBiteLock.RunLockedAsync(propertyId, work).ConfigureAwait(false);
            }
            catch (TailBiteConflictException)
            {
                throw ComplianceRequestException.Conflict(SharedLocationErrors.ChangedRefresh);
            }
            catch (TailBiteNotFoundException)
            {
                throw ComplianceRequestException.NotFound(ComplianceLocationErrors.LocationNotFound);
            }
        }

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            var result = await work().ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return result;
        }).ConfigureAwait(false);
    }

    /// <summary>As <see cref="RunAsync{T}"/>, for a write that answers nothing.</summary>
    public Task RunAsync(int propertyId, Func<Task> work, CancellationToken ct = default) =>
        RunAsync(propertyId, async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        }, ct);
}
