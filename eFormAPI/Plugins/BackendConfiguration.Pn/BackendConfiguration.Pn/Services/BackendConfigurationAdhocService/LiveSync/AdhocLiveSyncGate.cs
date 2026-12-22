#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System;
using System.Threading;
using System.Threading.Tasks;
using Access;
using Microsoft.Extensions.Caching.Memory;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>Whether this tenant sends live-update hints for adhoc changes (<see cref="AdhocSettings.LiveSyncEnabledName"/>).</summary>
public interface IAdhocLiveSyncGate
{
    Task<bool> IsEnabledAsync(CancellationToken ct = default);
}

/// <summary>
/// The setting on the write hot path: the row is re-read at most once per <see cref="Lifetime"/>. The entry carries its
/// own read time (no cache expiry) so the injected clock decides when it is stale.
/// </summary>
public sealed class AdhocLiveSyncGate(BackendConfigurationPnDbContext db, IMemoryCache cache, TimeProvider? time = null)
    : IAdhocLiveSyncGate
{
    public const string CacheKey = "adhoc-live-sync-enabled";

    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private sealed record Entry(bool Value, DateTimeOffset ReadAt);

    public async Task<bool> IsEnabledAsync(CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        if (cache.TryGetValue(CacheKey, out Entry? entry) && entry != null && now - entry.ReadAt < Lifetime)
        {
            return entry.Value;
        }

        var value = await AdhocSettings.IsLiveSyncEnabledAsync(db, ct);
        cache.Set(CacheKey, new Entry(value, now));
        return value;
    }
}
