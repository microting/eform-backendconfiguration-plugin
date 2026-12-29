#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Helpers;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Constants;

/// <summary>
/// MED-delete B (René, 29 Dec 2026): Ophør is the end state, nothing is deleted, and a worker whose resign date is more
/// than <see cref="Years"/> years ago is no longer listed anywhere: no worker list, picker, filter or count. Reports and
/// the data the worker collected keep their name, and a worker referenced by stored data still resolves by id; only
/// lists use this rule. It is worked out at read time from the SDK <c>Worker.ResignedAtDate</c>; nothing stored changes.
/// <para>
/// The boundary: a worker resigned on exactly the same calendar day <see cref="Years"/> years ago is still listed (the
/// mark is reached, not passed); from the next day on they are hidden. "Today" is the Danish calendar date, as the resign
/// date is entered. A resigned worker with no date (null, or DateTime.MinValue as the old page stores it) is listed.
/// </para>
/// </summary>
public static class ResignedWorkerRetention
{
    public const int Years = 5;

    /// <summary>A stored resign date before this is "no date" (the old page stores DateTime.MinValue).</summary>
    public static readonly DateTime NoDateBefore = new(1900, 1, 1);

    /// <summary>The earliest resign date that is still listed at <paramref name="utcNow"/> (its Danish calendar day).</summary>
    public static DateTime ListedFrom(DateTime utcNow) =>
        ComplianceFutureTaskGuard.TodayInCopenhagen(utcNow).AddYears(-Years);

    public static DateTime ListedFrom() => ListedFrom(DateTime.UtcNow);

    /// <summary>The rule for one worker. IndexDeviceUser states it inline in SQL: keep the two the same.</summary>
    public static bool IsListed(bool resigned, DateTime? resignedAt, DateTime listedFrom) =>
        !resigned || resignedAt == null || resignedAt.Value < NoDateBefore || resignedAt.Value >= listedFrom;

    /// <summary>
    /// The SDK site ids among <paramref name="siteIds"/> that are no longer listed: every live worker on the site is
    /// resigned, and the last of them resigned before <see cref="ListedFrom()"/>. A site with an active worker, or one
    /// resigned within the window, stays listed.
    /// </summary>
    public static async Task<HashSet<int>> HiddenSiteIdsAsync(MicrotingDbContext sdk, IEnumerable<int> siteIds,
        CancellationToken ct = default)
    {
        var ids = siteIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var listedFrom = ListedFrom();
        var workers = await sdk.SiteWorkers.AsNoTracking()
            .Where(sw => sw.SiteId != null && ids.Contains(sw.SiteId.Value)
                         && sw.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(sw => new { SiteId = sw.SiteId!.Value, sw.Worker.Resigned, sw.Worker.ResignedAtDate })
            .ToListAsync(ct).ConfigureAwait(false);
        return workers.GroupBy(x => x.SiteId)
            .Where(g => g.All(x => !IsListed(x.Resigned, x.ResignedAtDate, listedFrom)))
            .Select(g => g.Key)
            .ToHashSet();
    }

    /// <summary><paramref name="items"/> without those whose SDK site (<paramref name="siteId"/>) is no longer listed.</summary>
    public static async Task<List<T>> ListedOnlyAsync<T>(MicrotingDbContext sdk, IReadOnlyCollection<T> items,
        Func<T, int> siteId, CancellationToken ct = default)
    {
        var hidden = await HiddenSiteIdsAsync(sdk, items.Select(siteId), ct).ConfigureAwait(false);
        return items.Where(x => !hidden.Contains(siteId(x))).ToList();
    }
}

/// <summary>
/// <see cref="ResignedWorkerRetention"/> for services without the SDK at hand (Kemi's worker permission list). Optional
/// where it is used: without it nothing is filtered.
/// </summary>
public interface IListedWorkerFilter
{
    /// <summary>The SDK site ids among <paramref name="siteIds"/> that are no longer listed.</summary>
    Task<HashSet<int>> UnlistedSiteIdsAsync(IEnumerable<int> siteIds);
}

public sealed class ListedWorkerFilter(Microting.eFormApi.BasePn.Abstractions.IEFormCoreService coreHelper)
    : IListedWorkerFilter
{
    public async Task<HashSet<int>> UnlistedSiteIdsAsync(IEnumerable<int> siteIds)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        return await ResignedWorkerRetention.HiddenSiteIdsAsync(core.DbContextHelper.GetDbContext(), siteIds)
            .ConfigureAwait(false);
    }
}
