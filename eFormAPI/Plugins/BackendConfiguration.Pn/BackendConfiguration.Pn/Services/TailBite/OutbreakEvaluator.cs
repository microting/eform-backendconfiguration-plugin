// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Collections.Generic;
using System.Linq;

public static class OutbreakEvaluator
{
    public static IReadOnlyList<EvalDecision> Evaluate(EvaluationSnapshot snapshot, DateTime t, IReadOnlyList<int> newRowIds)
    {
        var rowsById = snapshot.Rows.ToDictionary(r => r.RowId);
        var rulesByLocation = snapshot.Rules.GroupBy(r => r.LocationId).ToDictionary(g => g.Key, g => g.First());
        var decisions = new List<EvalDecision>();

        // A row counts only at its own summing node (nearest rule's CountDepth); rows with no rule never count.
        int? OwnNode(EvalRow row)
        {
            var rule = NearestRule(snapshot, rulesByLocation, row.LocationId);
            return rule is null ? null : SummingNode(snapshot, row.LocationId, rule.CountDepth);
        }

        // Group the new rows by (summing node, rule): §6.2 steps 1-2.
        var groups = new Dictionary<int, (EvalRule Rule, List<int> RowIds)>();
        foreach (var rowId in newRowIds)
        {
            var row = rowsById[rowId];
            var rule = NearestRule(snapshot, rulesByLocation, row.LocationId);
            if (rule is null) continue;
            var node = SummingNode(snapshot, row.LocationId, rule.CountDepth);
            if (!groups.TryGetValue(node, out var group)) groups[node] = group = (rule, new List<int>());
            group.RowIds.Add(rowId);
        }

        foreach (var (node, (rule, rowIds)) in groups)
        {
            // Step 3: join an open outbreak on this node.
            var open = snapshot.OpenOutbreaks.FirstOrDefault(o => o.LocationId == node);
            if (open is not null)
            {
                decisions.Add(new JoinOutbreak(open.OutbreakId, rowIds));
                continue;
            }

            // Step 4: eligible rows owned by this node.
            var window = TimeSpan.FromDays(rule.WindowDays);
            var horizon = t + window;
            var eligible = snapshot.Rows
                .Where(r => !r.Cancelled && !r.LinkedToClosed && OwnNode(r) == node)
                .ToList();

            // Step 5: every window end among eligible EffectiveAt in [t, t+W].
            var ends = eligible.Select(r => r.EffectiveAt).Where(x => x >= t && x <= horizon).Distinct().OrderBy(x => x);
            foreach (var windowEnd in ends)
            {
                if (!FiresInWindow(rule, eligible, windowEnd)) continue;

                // Step 6: open at the earliest window end and link eligible rows in (end-W, t+W].
                var linked = eligible.Where(r => r.EffectiveAt > windowEnd - window && r.EffectiveAt <= horizon).Select(r => r.RowId).ToList();
                decisions.Add(new OpenNewOutbreak(node, rule.Id, rule.Version, windowEnd, linked));
                break;
            }
        }
        return decisions;
    }

    /// <summary>
    /// Whether the rule fires on some window of these rows: a window of the rule's length ending at one of their EffectiveAt
    /// (the moments a window can first reach a threshold) holding enough bitten (minor + severe) or severe pigs.
    /// </summary>
    public static bool FiresInSomeWindow(EvalRule rule, IReadOnlyCollection<EvalRow> rows)
        => rows.Select(r => r.EffectiveAt).Distinct().Any(windowEnd => FiresInWindow(rule, rows, windowEnd));

    // The rows in (windowEnd - W, windowEnd] reach the rule's bitten or severe threshold (§6.2 step 5).
    private static bool FiresInWindow(EvalRule rule, IEnumerable<EvalRow> rows, DateTime windowEnd)
    {
        var window = TimeSpan.FromDays(rule.WindowDays);
        var inWindow = rows.Where(r => r.EffectiveAt > windowEnd - window && r.EffectiveAt <= windowEnd).ToList();
        var bitten = inWindow.Sum(r => (long)r.Minor + r.Severe);
        var severe = inWindow.Sum(r => (long)r.Severe);
        return (rule.MinBittenPigs is { } mb && bitten >= mb) || (rule.MinSevere is { } ms && severe >= ms);
    }

    public static int Depth(EvaluationSnapshot snapshot, int locationId)
        => SelfAndAncestors(snapshot, locationId).Count() - 1;

    public static bool IsDescendantOrSelf(EvaluationSnapshot snapshot, int locationId, int ancestorId)
        => SelfAndAncestors(snapshot, locationId).Contains(ancestorId);

    /// <summary>The location itself, then each ancestor up to the root.</summary>
    private static IEnumerable<int> SelfAndAncestors(EvaluationSnapshot snapshot, int id)
    {
        for (int? cur = id; cur is { } c; cur = snapshot.Locations[c].ParentId)
            yield return c;
    }

    private static EvalRule? NearestRule(EvaluationSnapshot snapshot, IReadOnlyDictionary<int, EvalRule> rulesByLocation, int locationId)
        => SelfAndAncestors(snapshot, locationId)
            .Select(id => rulesByLocation.GetValueOrDefault(id))
            .FirstOrDefault(rule => rule is not null);

    private static int SummingNode(EvaluationSnapshot snapshot, int locationId, int countDepth)
    {
        var rootToLocation = SelfAndAncestors(snapshot, locationId).Reverse().ToList();
        return countDepth < rootToLocation.Count ? rootToLocation[countDepth] : locationId;
    }
}
