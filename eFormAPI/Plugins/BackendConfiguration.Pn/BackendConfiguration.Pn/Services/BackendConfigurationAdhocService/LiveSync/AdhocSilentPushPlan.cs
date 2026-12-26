#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System.Collections.Generic;
using System.Globalization;
using System.Linq;

/// <summary>One silent push: the site it goes to and its data-only payload.</summary>
public sealed record AdhocSilentPush(int SdkSiteId, IReadOnlyDictionary<string, string> Data);

/// <summary>
/// Turns the batches of one flush into silent pushes: one per (site, property) with the sorted task ids, collapsing to
/// a coarse <c>{type}</c>-only push per site past the caps (as eform's <c>CalendarChangeNotifier</c>). Pure; ids only.
/// </summary>
public static class AdhocSilentPushPlan
{
    public const string Type = "adhoc_changed";
    public const string TypeKey = "type", TaskIdsKey = "task_ids", PropertyIdKey = "property_id";
    internal const int MaxDistinctPairsPerFlush = 100;
    internal const int MaxTasksPerSitePerFlush = 5;

    public static IReadOnlyList<AdhocSilentPush> Build(IReadOnlyList<AdhocChangeBatch> batches)
    {
        var pairs = new HashSet<(int Site, int Property, int Task)>();
        foreach (var batch in batches)
        {
            foreach (var site in batch.SiteIds)
            {
                foreach (var task in batch.TaskIds)
                {
                    pairs.Add((site, batch.PropertyId, task));
                }
            }
        }

        if (pairs.Count == 0) return [];

        var allCoarse = pairs.Select(p => (p.Site, p.Task)).Distinct().Count() > MaxDistinctPairsPerFlush;
        var result = new List<AdhocSilentPush>();
        foreach (var site in pairs.GroupBy(p => p.Site).OrderBy(g => g.Key))
        {
            if (allCoarse || site.Select(p => p.Task).Distinct().Count() > MaxTasksPerSitePerFlush)
            {
                result.Add(new AdhocSilentPush(site.Key, new Dictionary<string, string> { [TypeKey] = Type }));
                continue;
            }

            foreach (var property in site.GroupBy(p => p.Property).OrderBy(g => g.Key))
            {
                var ids = property.Select(p => p.Task).Distinct().OrderBy(t => t)
                    .Select(t => t.ToString(CultureInfo.InvariantCulture));
                result.Add(new AdhocSilentPush(site.Key, new Dictionary<string, string>
                {
                    [TypeKey] = Type,
                    [TaskIdsKey] = string.Join(',', ids),
                    [PropertyIdKey] = property.Key.ToString(CultureInfo.InvariantCulture),
                }));
            }
        }

        return result;
    }
}
