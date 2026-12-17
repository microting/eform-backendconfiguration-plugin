#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceControlSets;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// Control sets ("Program") with the module switched on: the round trip, the fallback rhythm of an all-"Altid"
/// template, locked sets, copies, and the "in use" checks on sets and on part 2's template delete.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceControlSetServiceTests : ControlSetsServiceTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private static ControlSetTemplateModel Item(int templateId, ControlAppliesTo appliesTo = ControlAppliesTo.Property,
        int? fallbackType = null, int? fallbackEvery = null) => new()
    {
        ControlTemplateId = templateId, AppliesTo = appliesTo, FallbackRepeatType = fallbackType,
        FallbackRepeatEvery = fallbackEvery
    };

    private async Task ReplaceAsync(int setId, params ControlSetTemplateModel[] items)
    {
        var result = await SetsAsync(x => x.ReplaceTemplatesAsync(setId, items.ToList()));
        Assert.That(result.Success, Is.True, result.Message);
    }

    private async Task<ControlSetModel> GetAsync(int setId) => (await SetsAsync(x => x.GetAsync(setId))).Model;

    private async Task<string> SetStateAsync(int setId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var set = await db.ControlSets.AsNoTracking().SingleAsync(x => x.Id == setId);
        var rows = await db.ControlSetTemplates.AsNoTracking().Where(x => x.ControlSetId == setId).OrderBy(x => x.Id)
            .Select(x => $"{x.ControlTemplateId}/{x.AppliesTo}/{x.SortOrder}/{x.FallbackRepeatType}/{x.FallbackRepeatEvery}/{x.WorkflowState}/v{x.Version}")
            .ToListAsync();
        var versions = await db.ControlSetVersions.CountAsync(x => x.ControlSetId == setId);
        var rowVersions = await db.ControlSetTemplateVersions.CountAsync(x => x.ControlSetId == setId);
        return $"{set.Name}|{set.Description}|{set.WorkflowState}|v{set.Version}|{versions}|{rowVersions}|{string.Join(",", rows)}";
    }

    [Test]
    public async Task Create_List_Get_RoundTrip_KeepsOrderAndAppliesTo()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1),
            new SeedField("Bemærkning"), new SeedField("Tryk", FieldFrequencyUnit.Month, 3));
        var feed = await TemplateAsync("Fodersystem", new SeedField("Fodertrug rene", FieldFrequencyUnit.Week, 1));
        var setId = await NewSetAsync("Egne", "Vores egne kontroller");

        await ReplaceAsync(setId, Item(feed, ControlAppliesTo.EachStable), Item(water),
            Item(feed, ControlAppliesTo.EachOutdoor));

        var set = await GetAsync(setId);
        Assert.Multiple(() =>
        {
            Assert.That(set.Name, Is.EqualTo("Egne"));
            Assert.That(set.Description, Is.EqualTo("Vores egne kontroller"));
            Assert.That(set.IsLocked, Is.False);
            Assert.That(set.Templates.Select(x => (x.ControlTemplateId, x.AppliesTo, x.SortOrder)), Is.EqualTo(new[]
            {
                (feed, ControlAppliesTo.EachStable, 0), (water, ControlAppliesTo.Property, 1),
                (feed, ControlAppliesTo.EachOutdoor, 2)
            }));
            Assert.That(set.Templates.Select(x => x.TemplateName),
                Is.EqualTo(new[] { "Fodersystem", "Vandsystem", "Fodersystem" }));
            Assert.That(set.Templates.Select(x => x.FieldCount), Is.EqualTo(new[] { 1, 3, 1 }));
            Assert.That(set.Templates.Select(x => x.RhythmText),
                Is.EqualTo(new[] { "Hver uge (Fodertrug rene)", "Hver måned (Vandmåler aflæst)", "Hver uge (Fodertrug rene)" }));
            Assert.That(set.Templates.Select(x => x.FallbackRepeatType), Is.All.Null, "not all \"Altid\"");
        });

        // A new order and one template less: the order is the order sent.
        await ReplaceAsync(setId, Item(water), Item(feed, ControlAppliesTo.EachStable));
        set = await GetAsync(setId);
        Assert.That(set.Templates.Select(x => (x.ControlTemplateId, x.AppliesTo, x.SortOrder)),
            Is.EqualTo(new[] { (water, ControlAppliesTo.Property, 0), (feed, ControlAppliesTo.EachStable, 1) }));

        // The one removed comes back as the same row (the key is unique in any state).
        await ReplaceAsync(setId, Item(water), Item(feed, ControlAppliesTo.EachStable), Item(feed, ControlAppliesTo.EachOutdoor));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.ControlSetTemplates.CountAsync(x => x.ControlSetId == setId), Is.EqualTo(3));
        }

        var list = (await SetsAsync(x => x.ListAsync())).Model;
        var item = list.Single(x => x.Id == setId);
        Assert.Multiple(() =>
        {
            Assert.That(item.Name, Is.EqualTo("Egne"));
            Assert.That(item.TemplateCount, Is.EqualTo(3));
            Assert.That(item.IsLocked, Is.False);
            Assert.That(item.UpdatedSinceLastRun, Is.False, "no rollout");
        });

        // Renaming.
        var renamed = await SetsAsync(x => x.UpdateAsync(setId, new ControlSetCreateModel { Name = "  Egne kontroller " }));
        Assert.That(renamed.Success, Is.True, renamed.Message);
        Assert.That((await GetAsync(setId)).Name, Is.EqualTo("Egne kontroller"));
    }

    [Test]
    public async Task ReplaceTemplates_AllAltidTemplate_GetsFallbackMonth1()
    {
        var altid = await TemplateAsync("Gyllebeholder", new SeedField("Flydelag"), new SeedField("Skader"));
        var withNever = await TemplateAsync("Halm", new SeedField("Tørt"), new SeedField("Gammelt", FieldFrequencyUnit.Never));
        var weekly = await TemplateAsync("Foder", new SeedField("Trug", FieldFrequencyUnit.Week, 2));
        var chosen = await TemplateAsync("Vask", new SeedField("Vasket"));
        var setId = await NewSetAsync("Altid");

        await ReplaceAsync(setId, Item(altid), Item(withNever), Item(weekly), Item(chosen, fallbackType: 2, fallbackEvery: 2));

        var set = await GetAsync(setId);
        Assert.Multiple(() =>
        {
            Assert.That(set.Templates.Select(x => (x.FallbackRepeatType, x.FallbackRepeatEvery)), Is.EqualTo(new (int?, int?)[]
            {
                (3, 1), (3, 1), (null, null), (2, 2)
            }));
            Assert.That(set.Templates.Select(x => x.RhythmText),
                Is.EqualTo(new[] { "Hver måned", "Hver måned", "Hver 2. uge (Trug)", "Hver 2. uge" }));
        });
    }

    [Test]
    public async Task ReplaceTemplates_TemplateNotUsable_Answers400_NothingWritten()
    {
        var good = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        var removed = await TemplateAsync("Fjernet", new SeedField("Felt"));
        var logbook = await TemplateAsync("Logbog", new SeedField("Felt"));
        var deleted = await TemplatesAsync(x => x.DeleteAsync(removed));
        Assert.That(deleted.Success, Is.True, deleted.Message);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTemplates.Where(x => x.Id == logbook)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Type, ControlTemplateType.Logbook));
        }

        var setId = await NewSetAsync("Egne");
        await ReplaceAsync(setId, Item(good));
        var before = await SetStateAsync(setId);

        foreach (var bad in new[] { removed, logbook, 987654 })
        {
            Assert.That(await StatusOfAsync(() => SetsAsync(x => x.ReplaceTemplatesAsync(setId, [Item(good), Item(bad)]))),
                Is.EqualTo(400), $"template {bad}");
        }

        Assert.That(await StatusOfAsync(() => SetsAsync(x => x.ReplaceTemplatesAsync(setId,
            [Item(good, fallbackType: 3, fallbackEvery: 2)]))), Is.EqualTo(400), "fallback Month 2");
        Assert.That(await StatusOfAsync(() => SetsAsync(x => x.ReplaceTemplatesAsync(setId, [Item(good), Item(good)]))),
            Is.EqualTo(400), "twice");
        Assert.That(await SetStateAsync(setId), Is.EqualTo(before));
    }

    [Test]
    public async Task LockedSet_UpdateReplaceDelete_Answer409_NothingWritten()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        var feed = await TemplateAsync("Fodersystem", new SeedField("Trug", FieldFrequencyUnit.Week, 1));
        var setId = await NewSetAsync("Miljøtilsyn", "Microting");
        await ReplaceAsync(setId, Item(water));
        await LockSetAsync(setId);
        var before = await SetStateAsync(setId);

        Assert.Multiple(async () =>
        {
            Assert.That(await StatusOfAsync(() => SetsAsync(x => x.UpdateAsync(setId, new ControlSetCreateModel { Name = "Ny" }))),
                Is.EqualTo(409), "update");
            Assert.That(await StatusOfAsync(() => SetsAsync(x => x.ReplaceTemplatesAsync(setId, [Item(water), Item(feed)]))),
                Is.EqualTo(409), "replace");
            Assert.That(await StatusOfAsync(() => SetsAsync(x => x.ReplaceTemplatesAsync(setId, []))),
                Is.EqualTo(409), "replace with none");
            Assert.That(await StatusOfAsync(() => SetsAsync(x => x.DeleteAsync(setId))), Is.EqualTo(409), "delete");
        });

        Assert.That(await SetStateAsync(setId), Is.EqualTo(before));
        var set = await GetAsync(setId);
        Assert.That(set.IsLocked, Is.True);
        Assert.That((await SetsAsync(x => x.ListAsync())).Model.Single(x => x.Id == setId).IsLocked, Is.True);
    }

    [Test]
    public async Task Copy_IsUnlocked_HasSourceSetId_SameTemplatesInOrder()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        var tank = await TemplateAsync("Gyllebeholder", new SeedField("Flydelag"));
        var feed = await TemplateAsync("Fodersystem", new SeedField("Trug", FieldFrequencyUnit.Week, 1));
        var setId = await NewSetAsync("Miljøtilsyn", "Microting");
        await ReplaceAsync(setId, Item(feed, ControlAppliesTo.EachStable), Item(tank, ControlAppliesTo.EachOutdoor, 4, 1),
            Item(water));
        await LockSetAsync(setId);
        var source = await GetAsync(setId);

        var copied = await SetsAsync(x => x.CopyAsync(setId));
        Assert.That(copied.Success, Is.True, copied.Message);
        Assert.That(copied.Model, Is.Not.EqualTo(setId));

        var copy = await GetAsync(copied.Model);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var row = await db.ControlSets.AsNoTracking().SingleAsync(x => x.Id == copied.Model);
        Assert.Multiple(() =>
        {
            Assert.That(copy.Name, Is.EqualTo("Miljøtilsyn (kopi)"));
            Assert.That(copy.Description, Is.EqualTo("Microting"));
            Assert.That(copy.IsLocked, Is.False);
            Assert.That(row.SourceSetId, Is.EqualTo(setId));
            Assert.That(row.SourceKey, Is.Null);
            Assert.That(row.SourceVersion, Is.Null);
            Assert.That(copy.Templates.Select(x => (x.ControlTemplateId, x.AppliesTo, x.SortOrder, x.FallbackRepeatType,
                    x.FallbackRepeatEvery, x.RhythmText)),
                Is.EqualTo(source.Templates.Select(x => (x.ControlTemplateId, x.AppliesTo, x.SortOrder, x.FallbackRepeatType,
                    x.FallbackRepeatEvery, x.RhythmText))));
            Assert.That(copy.Templates.Select(x => x.ControlTemplateId), Is.EqualTo(new[] { feed, tank, water }));
        });

        // The copy is the tenant's own: it can be changed.
        var replaced = await SetsAsync(x => x.ReplaceTemplatesAsync(copied.Model, [Item(water)]));
        Assert.That(replaced.Success, Is.True, replaced.Message);
        Assert.That((await GetAsync(setId)).Templates, Has.Count.EqualTo(3), "the source is untouched");
    }

    [Test]
    public async Task DeleteSet_WithRollout_Answers409()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        var setId = await NewSetAsync("Egne");
        await ReplaceAsync(setId, Item(water));
        var rolloutId = await RolloutAsync(setId);
        var before = await SetStateAsync(setId);

        Assert.That(await StatusOfAsync(() => SetsAsync(x => x.DeleteAsync(setId))), Is.EqualTo(409));
        Assert.That(await SetStateAsync(setId), Is.EqualTo(before));

        // Control: once the rollout is gone, the set can be deleted, and its templates go with it.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlRollouts.Where(x => x.Id == rolloutId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
        }

        var deleted = await SetsAsync(x => x.DeleteAsync(setId));
        Assert.That(deleted.Success, Is.True, deleted.Message);
        await using var after = CreateFreshBackendConfigurationDbContext();
        Assert.That(await after.ControlSets.Where(x => x.Id == setId).Select(x => x.WorkflowState).SingleAsync(),
            Is.EqualTo(Removed));
        Assert.That(await after.ControlSetTemplates.Where(x => x.ControlSetId == setId).Select(x => x.WorkflowState)
            .ToListAsync(), Is.All.EqualTo(Removed));
        Assert.That((await SetsAsync(x => x.ListAsync())).Model.Select(x => x.Id), Does.Not.Contain(setId));
        Assert.That(await StatusOfAsync(() => SetsAsync(x => x.GetAsync(setId))), Is.EqualTo(404));
    }

    [Test]
    public async Task DeleteTemplate_InSet_Answers409()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        var setId = await NewSetAsync("Egne");
        await ReplaceAsync(setId, Item(water, ControlAppliesTo.EachRoom));

        Assert.That(await StatusOfAsync(() => TemplatesAsync(x => x.DeleteAsync(water))), Is.EqualTo(409));
        Assert.That((await TemplatesAsync(x => x.GetAsync(water))).Success, Is.True, "still there");

        // Control: out of the set, it can be deleted.
        await ReplaceAsync(setId);
        var deleted = await TemplatesAsync(x => x.DeleteAsync(water));
        Assert.That(deleted.Success, Is.True, deleted.Message);
    }

    [Test]
    public async Task DeleteTemplate_InDeletedSet_IsAllowed()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        var setId = await NewSetAsync("Egne");
        await ReplaceAsync(setId, Item(water));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlSets.Where(x => x.Id == setId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
        }

        var deleted = await TemplatesAsync(x => x.DeleteAsync(water));
        Assert.That(deleted.Success, Is.True, deleted.Message);
    }

    [Test]
    public async Task DeleteTemplate_WithLiveLink_Answers409()
    {
        foreach (var state in new[] { ControlState.NotStarted, ControlState.Running, ControlState.Paused })
        {
            var water = await TemplateAsync($"Vandsystem {state}", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
            await LinkAsync(water, state);

            Assert.That(await StatusOfAsync(() => TemplatesAsync(x => x.DeleteAsync(water))), Is.EqualTo(409), $"{state}");
            Assert.That((await TemplatesAsync(x => x.GetAsync(water))).Success, Is.True, $"{state}: still there");
        }
    }

    [Test]
    public async Task DeleteTemplate_OnlyClosedLinks_IsAllowed()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        await LinkAsync(water, ControlState.Closed);
        var removedLink = await LinkAsync(water, ControlState.Running, generation: 2);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTaskLinks.Where(x => x.Id == removedLink.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
        }

        var deleted = await TemplatesAsync(x => x.DeleteAsync(water));
        Assert.That(deleted.Success, Is.True, deleted.Message);
        Assert.That(await StatusOfAsync(() => TemplatesAsync(x => x.GetAsync(water))), Is.EqualTo(404));
    }

    [Test]
    public async Task List_UpdatedSinceLastRun_OnlyWhenChangedAfterTheLatestRun()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        var changed = await NewSetAsync("Ændret efter kørsel");
        var unchanged = await NewSetAsync("Uændret");
        var neverRun = await NewSetAsync("Aldrig kørt");
        foreach (var setId in new[] { changed, unchanged, neverRun })
        {
            await ReplaceAsync(setId, Item(water));
        }

        var now = DateTime.UtcNow;
        var changedRollout = await RolloutAsync(changed);
        await RunAsync(changedRollout, now.AddHours(-2));
        await RunAsync(changedRollout, now.AddHours(-1), runNumber: 2);
        await RunAsync(await RolloutAsync(unchanged), now.AddHours(1));
        await RolloutAsync(neverRun);

        var list = (await SetsAsync(x => x.ListAsync())).Model.ToDictionary(x => x.Id);
        Assert.Multiple(() =>
        {
            Assert.That(list[changed].UpdatedSinceLastRun, Is.True, "changed after its latest run");
            Assert.That(list[unchanged].UpdatedSinceLastRun, Is.False, "run after its last change");
            Assert.That(list[neverRun].UpdatedSinceLastRun, Is.False, "never run");
        });
    }
}
