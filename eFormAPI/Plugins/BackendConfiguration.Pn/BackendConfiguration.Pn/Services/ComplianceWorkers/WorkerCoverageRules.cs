#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using System.Collections.Generic;
using System.Linq;
using Infrastructure.Models.ComplianceWorkers;

/// <summary>One worker's change: Ophør (<see cref="Resign"/>) or the groups and properties a Redigér takes off.</summary>
internal sealed record CoverageChange(
    int SiteId,
    IReadOnlyCollection<int> TagIds,
    IReadOnlyCollection<int> PropertyIds,
    IReadOnlyCollection<int> RemovedTagIds,
    IReadOnlyCollection<int> RemovedPropertyIds,
    bool Resign);

/// <summary>A group (SDK tag) on a property.</summary>
internal readonly record struct CoveragePair(int PropertyId, int TagId);

/// <summary>What a group is responsible for on a property: open tasks and the rollouts that use it there.</summary>
internal readonly record struct PairDuties(int OpenCount, int Rollouts)
{
    public bool Any => OpenCount + Rollouts > 0;
}

/// <summary>A pair nobody covers after the change: required (it has duties) or Miljøteam only.</summary>
internal sealed record CoverageGap(CoveragePair Pair, bool Required, PairDuties Duties);

/// <summary>The takeovers to write (move first), or why the save may not go on.</summary>
internal sealed record TakeoverResolution(bool Invalid, bool Unresolved, IReadOnlyList<WorkerTakeoverModel> Moves);

/// <summary>
/// R10's rule, kept pure: a group with duties on a property keeps at least one active member with access there, and
/// the last Miljøteam member on a property is offered a successor (M9: it may be left without one).
/// </summary>
internal static class WorkerCoverageRules
{
    /// <summary>Every pair the worker could cover: each of their groups on each of their properties.</summary>
    public static IEnumerable<CoveragePair> HeldPairs(CoverageChange change) =>
        change.PropertyIds.Distinct().SelectMany(p => change.TagIds.Distinct().Select(t => new CoveragePair(p, t)));

    public static bool Loses(CoverageChange change, CoveragePair pair) =>
        change.Resign || change.RemovedTagIds.Contains(pair.TagId) || change.RemovedPropertyIds.Contains(pair.PropertyId);

    /// <summary>
    /// The pairs the changes leave uncovered. A worker loses a pair only when they are one of its live members
    /// (<paramref name="members"/>); the pair is a gap when no member is left once every worker of the request who
    /// loses it is taken out.
    /// </summary>
    public static List<CoverageGap> Gaps(IEnumerable<CoverageChange> changes,
        IReadOnlyDictionary<CoveragePair, HashSet<int>> members, IReadOnlyDictionary<CoveragePair, PairDuties> duties,
        int? miljoeteamTagId)
    {
        var leavingByPair = new Dictionary<CoveragePair, HashSet<int>>();
        foreach (var change in changes)
        {
            foreach (var pair in HeldPairs(change).Where(p => Loses(change, p)))
            {
                if (!members.TryGetValue(pair, out var pairMembers) || !pairMembers.Contains(change.SiteId))
                {
                    continue;
                }

                if (!leavingByPair.TryGetValue(pair, out var leaving))
                {
                    leavingByPair[pair] = leaving = [];
                }

                leaving.Add(change.SiteId);
            }
        }

        var gaps = new List<CoverageGap>();
        foreach (var (pair, leaving) in leavingByPair)
        {
            if (members[pair].Any(siteId => !leaving.Contains(siteId)))
            {
                continue;
            }

            var pairDuties = duties.GetValueOrDefault(pair);
            if (pairDuties.Any || pair.TagId == miljoeteamTagId)
            {
                gaps.Add(new CoverageGap(pair, pairDuties.Any, pairDuties));
            }
        }

        return gaps.OrderBy(x => x.Pair.PropertyId).ThenBy(x => x.Pair.TagId).ToList();
    }

    /// <summary>
    /// Every required gap needs a takeover; a Miljøteam gap needs one or <paramref name="skipMiljoeteam"/>. A successor
    /// must be active and not one of the leaving workers. A takeover for a pair that is no longer a gap is ignored:
    /// someone covered it meanwhile.
    /// </summary>
    public static TakeoverResolution Resolve(IReadOnlyCollection<CoverageGap> gaps,
        IReadOnlyCollection<WorkerTakeoverModel>? takeovers, bool skipMiljoeteam, IReadOnlySet<int> leavingSiteIds,
        IReadOnlySet<int> activeSiteIds)
    {
        var moves = new List<WorkerTakeoverModel>();
        var unresolved = false;
        foreach (var gap in gaps)
        {
            var takeover = takeovers?.FirstOrDefault(x =>
                x.PropertyId == gap.Pair.PropertyId && x.TagId == gap.Pair.TagId);
            if (takeover == null)
            {
                unresolved |= gap.Required || !skipMiljoeteam;
                continue;
            }

            if (leavingSiteIds.Contains(takeover.SuccessorSiteId) || !activeSiteIds.Contains(takeover.SuccessorSiteId))
            {
                return new TakeoverResolution(true, false, []);
            }

            moves.Add(takeover);
        }

        return new TakeoverResolution(false, unresolved, moves);
    }
}
