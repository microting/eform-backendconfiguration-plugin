#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// E1, Program's Kontroller list and "Ny kontrol" (spec 2026-12-28-compliance-program-skallen-design, sections 1, 2
/// and calls 4 and 5): the list's run fields per kind, a set made with its templates in one request, the name rules,
/// the copy of Microting's set, and a delete after a run.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceKontrollerListTests : ComplianceRolloutTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private static ControlSetTemplateModel Item(int templateId, ControlAppliesTo appliesTo = ControlAppliesTo.Property) =>
        new() { ControlTemplateId = templateId, AppliesTo = appliesTo };

    private static ControlSetCreateModel Named(string name, params int[] templateIds) => new()
    {
        Name = name, Templates = templateIds.Select(id => Item(id)).ToList()
    };

    private async Task<int> StatusOfCreateAsync(ControlSetCreateModel model) =>
        await StatusOfAsync(() => SetsAsync(x => x.CreateAsync(model)));

    private async Task<string> ErrorOfAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (Services.ComplianceTemplates.ComplianceRequestException e)
        {
            return string.Join(",", e.ErrorKeys);
        }

        return "";
    }

    private async Task<int> LiveSetCountAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlSets.CountAsync(x => x.WorkflowState != Removed);
    }

    /// <summary>Microting's set as the publisher writes it: locked, with the source key "miljoetilsyn".</summary>
    private async Task<int> MiljoetilsynAsync(params (int TemplateId, ControlAppliesTo AppliesTo)[] rows)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var set = new ControlSet { Name = "Miljøtilsyn", IsLocked = true, SourceKey = "miljoetilsyn", SourceVersion = 1 };
        await set.Create(db);
        for (var i = 0; i < rows.Length; i++)
        {
            await new ControlSetTemplate
            {
                ControlSetId = set.Id, ControlTemplateId = rows[i].TemplateId, AppliesTo = rows[i].AppliesTo,
                SortOrder = i
            }.Create(db);
        }

        return set.Id;
    }

    [Test]
    public async Task List_GivesKind_RunFields_AndTheFirstFourTaskNames()
    {
        var names = new[] { "Vandsystem", "Ventilation", "Siloer", "Fodersystem", "Gyllepumper" };
        var templates = new List<int>();
        foreach (var name in names)
        {
            templates.Add(await TemplateAsync(name, new SeedField("Tjek", FieldFrequencyUnit.Month, 1)));
        }

        var miljoetilsyn = await MiljoetilsynAsync((templates[0], ControlAppliesTo.Property));
        var own = (await SetsAsync(x => x.CreateAsync(Named("Vandrunde", templates.ToArray())))).Model;
        var neverRun = (await SetsAsync(x => x.CreateAsync(Named("Aldrig kørt", templates[1])))).Model;

        // Two rollouts of the own set (made before E2): the newest is "its run".
        var older = await RolloutAsync(own);
        await RunAsync(older, DateTime.UtcNow.AddDays(-3));
        var newest = await RolloutAsync(own);
        var first = DateTime.UtcNow.AddDays(-2);
        var second = DateTime.UtcNow.AddDays(-1);
        await RunAsync(newest, first);
        await RunAsync(newest, second, runNumber: 2);
        var other = await SeedPropertyAsync("Anden ejendom");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await new ControlRolloutProperty { ControlRolloutId = newest, PropertyId = PropertyId }.Create(db);
            var removed = new ControlRolloutProperty { ControlRolloutId = newest, PropertyId = other };
            await removed.Create(db);
            await removed.Delete(db);
            await new ControlRolloutProperty { ControlRolloutId = older, PropertyId = other }.Create(db);
        }

        var list = (await SetsAsync(x => x.ListAsync())).Model;
        Assert.That(list.Select(x => x.Id), Is.EqualTo(new[] { miljoetilsyn, neverRun, own }),
            "Miljøtilsyn first, then the own controls by name");
        var byId = list.ToDictionary(x => x.Id);
        Assert.Multiple(() =>
        {
            Assert.That(byId[miljoetilsyn].Kind, Is.EqualTo(ControlSetKinds.Miljoetilsyn));
            Assert.That(byId[miljoetilsyn].RolloutId, Is.Null);
            Assert.That(byId[miljoetilsyn].RunCount, Is.Zero);
            Assert.That(byId[miljoetilsyn].LastRunAt, Is.Null);
            Assert.That(byId[miljoetilsyn].TaskNames, Is.EqualTo(new[] { "Vandsystem" }));

            Assert.That(byId[own].Kind, Is.EqualTo(ControlSetKinds.Own));
            Assert.That(byId[own].RolloutId, Is.EqualTo(newest));
            Assert.That(byId[own].RunCount, Is.EqualTo(2));
            Assert.That(byId[own].LastRunAt, Is.EqualTo(second).Within(TimeSpan.FromSeconds(1)));
            Assert.That(byId[own].PropertyCount, Is.EqualTo(1), "live properties of the newest rollout only");
            Assert.That(byId[own].TemplateCount, Is.EqualTo(5));
            Assert.That(byId[own].TaskNames, Is.EqualTo(names.Take(4)));

            Assert.That(byId[neverRun].RolloutId, Is.Null);
            Assert.That(byId[neverRun].RunCount, Is.Zero);
            Assert.That(byId[neverRun].PropertyCount, Is.Zero);
            Assert.That(byId[neverRun].TaskNames, Is.EqualTo(new[] { "Ventilation" }));
        });
    }

    [Test]
    public async Task List_ALockedSetWithAnotherKey_IsNotMiljoetilsyn()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Tjek", FieldFrequencyUnit.Month, 1));
        var setId = await SetWithAsync("Microting-sæt", (water, ControlAppliesTo.Property));
        await LockSetAsync(setId);

        var item = (await SetsAsync(x => x.ListAsync())).Model.Single(x => x.Id == setId);
        Assert.That((item.IsLocked, item.Kind), Is.EqualTo((true, ControlSetKinds.Own)));
    }

    [Test]
    public async Task Create_WithTemplates_SavesNameAndTemplatesInOneRequest()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Tjek", FieldFrequencyUnit.Month, 1));
        var always = await TemplateAsync("Altid", new SeedField("Bemærkning"));

        var created = await SetsAsync(x => x.CreateAsync(Named("  Vandrunde ", always, water)));
        Assert.That(created.Success, Is.True, created.Message);

        var set = (await SetsAsync(x => x.GetAsync(created.Model))).Model;
        Assert.Multiple(() =>
        {
            Assert.That(set.Name, Is.EqualTo("Vandrunde"));
            Assert.That(set.Templates.Select(x => (x.ControlTemplateId, x.AppliesTo, x.SortOrder)),
                Is.EqualTo(new[] { (always, ControlAppliesTo.Property, 0), (water, ControlAppliesTo.Property, 1) }),
                "in the order ticked");
            Assert.That(set.Templates.Select(x => (x.FallbackRepeatType, x.FallbackRepeatEvery)),
                Is.EqualTo(new (int?, int?)[] { (3, 1), (null, null) }), "an all-\"Altid\" template gets \"Hver måned\"");
        });
    }

    [Test]
    public async Task Create_WithNoTemplates_OrAnUnusableOne_IsRefused_AndMakesNoSet()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Tjek", FieldFrequencyUnit.Month, 1));
        var before = await LiveSetCountAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(await ErrorOfAsync(() => SetsAsync(x => x.CreateAsync(Named("Tom")))),
                Is.EqualTo(ComplianceControlSetErrors.SetNoTemplates), "Vælg mindst én opgave");
            Assert.That(await StatusOfCreateAsync(Named("Ukendt", water, 987654)), Is.EqualTo(400), "unknown template");
            Assert.That(await StatusOfCreateAsync(Named("To gange", water, water)), Is.EqualTo(400), "the same twice");
        });
        Assert.That(await LiveSetCountAsync(), Is.EqualTo(before), "nothing written");

        // Without a list the old call still makes an empty set.
        Assert.That((await SetsAsync(x => x.CreateAsync(new ControlSetCreateModel { Name = "Tom" }))).Success, Is.True);
    }

    [Test]
    public async Task Name_MustBeFreeAmongOwnSets_AndMiljoetilsynIsReserved()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Tjek", FieldFrequencyUnit.Month, 1));
        await MiljoetilsynAsync((water, ControlAppliesTo.Property));
        var own = (await SetsAsync(x => x.CreateAsync(Named("Vandrunde", water)))).Model;
        var other = (await SetsAsync(x => x.CreateAsync(Named("Foderrunde", water)))).Model;
        var gone = (await SetsAsync(x => x.CreateAsync(Named("Slettet", water)))).Model;
        Assert.That((await SetsAsync(x => x.DeleteAsync(gone))).Success, Is.True);

        Assert.Multiple(async () =>
        {
            Assert.That(await ErrorOfAsync(() => SetsAsync(x => x.CreateAsync(Named(" vandrunde ", water)))),
                Is.EqualTo(ComplianceControlSetErrors.SetNameTaken), "another own set's name, case and spaces ignored");
            Assert.That(await ErrorOfAsync(() => SetsAsync(x => x.CreateAsync(Named("MILJØTILSYN", water)))),
                Is.EqualTo(ComplianceControlSetErrors.SetNameTaken), "Microting's name");
            Assert.That(await ErrorOfAsync(() => SetsAsync(x => x.UpdateAsync(other, Named("Vandrunde", water)))),
                Is.EqualTo(ComplianceControlSetErrors.SetNameTaken), "a rename to another set's name");
            Assert.That(await ErrorOfAsync(() => SetsAsync(x => x.UpdateAsync(other,
                new ControlSetCreateModel { Name = "Miljøtilsyn" }))), Is.EqualTo(ComplianceControlSetErrors.SetNameTaken));
        });

        Assert.Multiple(async () =>
        {
            Assert.That((await SetsAsync(x => x.UpdateAsync(own, Named("Vandrunde", water)))).Success, Is.True,
                "its own name");
            Assert.That((await SetsAsync(x => x.CreateAsync(Named("Slettet", water)))).Success, Is.True,
                "a deleted set's name is free");
        });
    }

    [Test]
    public async Task Update_WithTemplates_ReplacesNameAndTemplatesTogether_AndARefusedListChangesNothing()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Tjek", FieldFrequencyUnit.Month, 1));
        var feed = await TemplateAsync("Fodersystem", new SeedField("Trug", FieldFrequencyUnit.Week, 1));
        var setId = (await SetsAsync(x => x.CreateAsync(Named("Vandrunde", water)))).Model;

        Assert.That(await StatusOfAsync(() => SetsAsync(x => x.UpdateAsync(setId, Named("Ny", feed, 987654)))),
            Is.EqualTo(400));
        Assert.That(await ErrorOfAsync(() => SetsAsync(x => x.UpdateAsync(setId, Named("Ny")))),
            Is.EqualTo(ComplianceControlSetErrors.SetNoTemplates));
        var unchanged = (await SetsAsync(x => x.GetAsync(setId))).Model;
        Assert.That((unchanged.Name, unchanged.Templates.Single().ControlTemplateId), Is.EqualTo(("Vandrunde", water)));

        var updated = await SetsAsync(x => x.UpdateAsync(setId, Named("Vand og foder", feed, water)));
        Assert.That(updated.Success, Is.True, updated.Message);
        var set = (await SetsAsync(x => x.GetAsync(setId))).Model;
        Assert.That((set.Name, set.Templates.Select(x => x.ControlTemplateId).ToList()),
            Is.EqualTo(("Vand og foder", new List<int> { feed, water })));
    }

    [Test]
    public async Task CopyOfMiljoetilsyn_HasEachTemplateOnce_OnTheProperty_WithAFreeName()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Tjek", FieldFrequencyUnit.Month, 1));
        var tank = await TemplateAsync("Gyllebeholder", new SeedField("Flydelag", FieldFrequencyUnit.Month, 1));
        var miljoetilsyn = await MiljoetilsynAsync((water, ControlAppliesTo.Property), (tank, ControlAppliesTo.EachOutdoor),
            (tank, ControlAppliesTo.EachStable));

        var first = await SetsAsync(x => x.CopyAsync(miljoetilsyn));
        var second = await SetsAsync(x => x.CopyAsync(miljoetilsyn));
        Assert.That(first.Success && second.Success, Is.True);

        var copy = (await SetsAsync(x => x.GetAsync(first.Model))).Model;
        Assert.Multiple(async () =>
        {
            Assert.That(copy.Name, Is.EqualTo("Miljøtilsyn (kopi)"));
            Assert.That(copy.IsLocked, Is.False);
            Assert.That(copy.Templates.Select(x => (x.ControlTemplateId, x.AppliesTo, x.SortOrder)),
                Is.EqualTo(new[] { (water, ControlAppliesTo.Property, 0), (tank, ControlAppliesTo.Property, 1) }));
            Assert.That((await SetsAsync(x => x.GetAsync(second.Model))).Model.Name, Is.EqualTo("Miljøtilsyn (kopi 2)"));
        });
    }

    [Test]
    public async Task Delete_AfterARun_IsAllowed_AndTheRolloutCanNoLongerRun()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Tjek", FieldFrequencyUnit.Month, 1));
        var setId = (await SetsAsync(x => x.CreateAsync(Named("Vandrunde", water)))).Model;
        var group = await SeedWorkerTagAsync("Miljøteam", PropertyId, SiteId);
        var rolloutId = await CreateRolloutAsync(NewRollout(setId, group, PropertyId));
        var run = await StartRunAsync(rolloutId);
        Assert.That((await RunPropertyAsync(rolloutId, run.RunId, PropertyId)).Success, Is.True);

        var deleted = await SetsAsync(x => x.DeleteAsync(setId));
        Assert.That(deleted.Success, Is.True, deleted.Message);

        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.Multiple(async () =>
        {
            Assert.That(await db.ControlRollouts.AnyAsync(x => x.Id == rolloutId && x.WorkflowState != Removed),
                Is.True, "the setup stays in Planlægning");
            Assert.That(await db.ControlTaskLinks.CountAsync(x => x.ControlRolloutId == rolloutId &&
                    x.WorkflowState != Removed), Is.EqualTo(1), "its control is untouched");
            Assert.That(await StatusOfAsync(() => RolloutsAsync(x => x.StartRunAsync(rolloutId))), Is.EqualTo(404),
                "no new run");
            Assert.That(await StatusOfAsync(() => RolloutsAsync(x => x.RunPropertyAsync(rolloutId, run.RunId, PropertyId))),
                Is.EqualTo(404), "nor a property of the run that was going");
        });
    }

    [Test]
    public async Task Delete_WhileARunWaitsForThePropertyLock_TheRunStops_AndChangesNoTask()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Tjek", FieldFrequencyUnit.Month, 1));
        var setId = (await SetsAsync(x => x.CreateAsync(Named("Vandløb", water)))).Model;
        var group = await SeedWorkerTagAsync("Driftsteam", PropertyId, SiteId);
        var rolloutId = await CreateRolloutAsync(NewRollout(setId, group, PropertyId));
        var first = await StartRunAsync(rolloutId);
        Assert.That((await RunPropertyAsync(rolloutId, first.RunId, PropertyId)).Success, Is.True);
        var second = await StartRunAsync(rolloutId);

        // Another request holds the property's lock, so the run passes its first check and waits.
        await using var holder = CreateFreshBackendConfigurationDbContext();
        await holder.Database.OpenConnectionAsync();
        var database = (await holder.Database.SqlQueryRaw<string>("SELECT DATABASE() AS `Value`").ToListAsync()).Single();
        var lockName = Services.ComplianceRollouts.ComplianceRolloutService.PropertyLockNameFor(database, PropertyId);
        Assert.That((await holder.Database.SqlQueryRaw<int?>("SELECT GET_LOCK({0}, 0) AS `Value`", lockName)
            .ToListAsync()).Single(), Is.EqualTo(1));
        var run = StatusOfAsync(() => RolloutsAsync(x => x.RunPropertyAsync(rolloutId, second.RunId, PropertyId)));
        await using (var watch = CreateFreshBackendConfigurationDbContext())
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((await watch.Database.SqlQueryRaw<int>(
                       "SELECT COUNT(*) AS `Value` FROM information_schema.PROCESSLIST WHERE STATE = 'User lock' AND DB = DATABASE()")
                   .ToListAsync()).Single() == 0)
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "the run never waited for the property lock");
                Assert.That(run.IsCompleted, Is.False, "the run went on without the property lock");
                await Task.Delay(100);
            }
        }

        var deleted = await SetsAsync(x => x.DeleteAsync(setId));
        Assert.That(deleted.Success, Is.True, deleted.Message);
        await holder.Database.ExecuteSqlRawAsync("SELECT RELEASE_LOCK({0})", lockName);

        Assert.That(await run, Is.EqualTo(404), "the run stops once it has the lock");
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlTaskLinks.CountAsync(x => x.ControlRolloutId == rolloutId &&
            x.WorkflowState != Removed), Is.EqualTo(1), "its control is not left out");
    }
}
