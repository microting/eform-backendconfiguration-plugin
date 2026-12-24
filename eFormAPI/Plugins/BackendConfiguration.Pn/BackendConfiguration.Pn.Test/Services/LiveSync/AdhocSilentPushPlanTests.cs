#nullable enable
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Hubs;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services.LiveSync;

[TestFixture]
public class AdhocSilentPushPlanTests
{
    private static AdhocChangeBatch Batch(int property, int[] tasks, int[] sites, string kind = AdhocChangeKinds.Changed) =>
        new(property, tasks, new HashSet<int>(sites), kind);

    private static Dictionary<string, string> Full(string taskIds, string propertyId) => new()
    {
        ["type"] = "adhoc_changed", ["task_ids"] = taskIds, ["property_id"] = propertyId,
    };

    [Test]
    public void One_push_per_site_and_property_with_sorted_task_ids()
    {
        var plan = AdhocSilentPushPlan.Build([Batch(7, [12, 10], [1, 2])]);

        Assert.That(plan.Select(p => p.SdkSiteId), Is.EqualTo(new[] { 1, 2 }));
        Assert.That(plan.Select(p => p.Data), Is.All.EquivalentTo(Full("10,12", "7")));
    }

    [Test]
    public void Removed_and_changed_for_the_same_site_merge()
    {
        var plan = AdhocSilentPushPlan.Build(
        [
            Batch(7, [10], [1], AdhocChangeKinds.Removed),
            Batch(7, [11], [1], AdhocChangeKinds.Changed),
        ]);

        Assert.That(plan, Has.Count.EqualTo(1));
        Assert.That(plan[0].Data, Is.EquivalentTo(Full("10,11", "7")));
    }

    [Test]
    public void A_site_on_two_properties_gets_two_pushes()
    {
        var plan = AdhocSilentPushPlan.Build([Batch(8, [20], [1]), Batch(7, [10], [1])]);

        Assert.That(plan.Select(p => p.Data["property_id"]), Is.EqualTo(new[] { "7", "8" }));
        Assert.That(plan.Select(p => p.SdkSiteId), Is.All.EqualTo(1));
    }

    [Test]
    public void Six_tasks_for_one_site_collapse_that_site_only()
    {
        var plan = AdhocSilentPushPlan.Build([Batch(7, [1, 2, 3, 4, 5, 6], [1]), Batch(7, [1], [2])]);

        Assert.That(plan, Has.Count.EqualTo(2));
        Assert.That(plan[0].SdkSiteId, Is.EqualTo(1));
        Assert.That(plan[0].Data, Is.EquivalentTo(new Dictionary<string, string> { ["type"] = "adhoc_changed" }));
        Assert.That(plan[1].Data, Is.EquivalentTo(Full("1", "7")));
    }

    [Test]
    public void Over_100_pairs_collapse_to_one_coarse_push_per_site()
    {
        // 30 sites; 101 (site, task) pairs, never more than 5 tasks for a site.
        var batches = new List<AdhocChangeBatch>();
        for (var i = 0; i < 101; i++) batches.Add(Batch(7, [1000 + i], [i % 30 + 1]));

        var plan = AdhocSilentPushPlan.Build(batches);

        Assert.That(plan, Has.Count.EqualTo(30));
        Assert.That(plan.Select(p => p.Data), Is.All.EquivalentTo(new Dictionary<string, string> { ["type"] = "adhoc_changed" }));
    }

    [Test]
    public void Exactly_100_pairs_are_not_collapsed()
    {
        var batches = new List<AdhocChangeBatch>();
        for (var i = 0; i < 100; i++) batches.Add(Batch(7, [1000 + i], [i % 30 + 1]));

        var plan = AdhocSilentPushPlan.Build(batches);

        Assert.That(plan, Has.Count.EqualTo(30));
        Assert.That(plan.Select(p => p.Data.Count), Is.All.EqualTo(3));
    }

    [Test]
    public void No_sites_no_pushes()
    {
        Assert.That(AdhocSilentPushPlan.Build([Batch(7, [10], [])]), Is.Empty);
        Assert.That(AdhocSilentPushPlan.Build([]), Is.Empty);
    }
}
