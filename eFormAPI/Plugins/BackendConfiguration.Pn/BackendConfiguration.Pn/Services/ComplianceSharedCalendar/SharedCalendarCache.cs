#nullable enable
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceSharedCalendar;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;

namespace BackendConfiguration.Pn.Services.ComplianceSharedCalendar;

/// <summary>
/// The public calendar's answers, kept <see cref="Lifetime"/> (spec section 5, step 6). The key is the property, the
/// link's language (control titles depend on it) and the range, not the code: the lookup runs before the cache, so a
/// dead code never reaches it. Every entry of a property carries that property's eviction token, so
/// <see cref="EvictProperty"/> (the sets are saved) drops them all at once, which <see cref="IMemoryCache"/> alone
/// cannot do.
/// </summary>
public sealed class SharedCalendarCache(IMemoryCache cache)
{
    internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<int, CancellationTokenSource> _evictions = new();

    /// <summary>Private, so no other user of the shared <see cref="IMemoryCache"/> can hit or overwrite an entry.</summary>
    private sealed record Key(int PropertyId, int LanguageId, DateOnly From, DateOnly To);

    /// <summary>
    /// The kept answer, or <paramref name="read"/>'s, kept from now on. A read that throws keeps nothing. The
    /// property's eviction token is taken before the read, so an eviction during the read drops its answer too.
    /// </summary>
    public async Task<SharedCalendarModel> GetOrReadAsync(int propertyId, int languageId, DateOnly from, DateOnly to,
        Func<Task<SharedCalendarModel>> read)
    {
        var key = new Key(propertyId, languageId, from, to);
        if (cache.TryGetValue(key, out SharedCalendarModel? kept))
        {
            return kept!; // only answers are ever set
        }

        var eviction = _evictions.GetOrAdd(propertyId, _ => new CancellationTokenSource()).Token;
        var answer = await read().ConfigureAwait(false);
        cache.Set(key, answer, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Lifetime }
            .AddExpirationToken(new CancellationChangeToken(eviction)));
        return answer;
    }

    /// <summary>Drops every kept answer of the property (its sets were saved).</summary>
    public void EvictProperty(int propertyId)
    {
        // Not disposed: a reader that took the source just before may still ask it for its token.
        if (_evictions.TryRemove(propertyId, out var source))
        {
            source.Cancel();
        }
    }
}
