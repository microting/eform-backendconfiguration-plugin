#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using Microsoft.EntityFrameworkCore;

/// <summary>The rollout list names each rollout's set by id, so two sets with the same name are told apart.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceRolloutListSetIdTests : ComplianceRolloutTestBase
{
    [Test]
    public async Task List_CarriesTheSetId_OfEachRollout()
    {
        var first = await NewSetAsync("Egne");
        // Two own sets can no longer share a name (E1); two made before that rule still can.
        var second = await NewSetAsync("Egne 2");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlSets.Where(x => x.Id == second).ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, "Egne"));
        }
        var firstRollout = await RolloutAsync(first);
        var secondRollout = await RolloutAsync(second);

        var list = await RolloutsAsync(x => x.ListAsync());

        Assert.That(list.Success, Is.True, list.Message);
        Assert.That(list.Model.Select(x => (x.Id, x.ControlSetId, x.SetName)).OrderBy(x => x.Id),
            Is.EqualTo(new[] { (firstRollout, first, "Egne"), (secondRollout, second, "Egne") }));
    }
}
