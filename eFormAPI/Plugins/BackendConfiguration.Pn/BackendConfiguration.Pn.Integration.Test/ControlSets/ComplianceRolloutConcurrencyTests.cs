#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Models;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

/// <summary>
/// Rollout requests that meet: many creates on one property and one form, an ordinary calendar create in the middle
/// of a rollout, and two requests for the same property at once (Review Focus 1). Each control gets its own task,
/// found by id, never by guessing.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceRolloutConcurrencyTests : ComplianceRolloutTestBase
{
    [Test]
    public async Task FiftyParallelCreates_OnePropertyOneForm_EachGetOwnTask()
    {
        var property = await SeedPropertyAsync("Halvtreds");
        var group = await SeedWorkerTagAsync("Halvtredshold", property, SiteId);
        for (var i = 1; i <= 50; i++)
        {
            await PlaceAsync(property, PropertyLocationKind.Outdoor, $"Tank {i:00}");
        }

        var template = await TemplateAsync("Gyllebeholder", new SeedField("Flydelag", FieldFrequencyUnit.Month, 1));
        var rolloutId = await CreateRolloutAsync(NewRollout(
            await SetWithAsync("Halvtredssæt", (template, ControlAppliesTo.EachOutdoor)), group, property));
        var run = await StartRunAsync(rolloutId);
        await using var read = CreateFreshBackendConfigurationDbContext();
        var rollout = await read.ControlRollouts.Include(x => x.Properties).SingleAsync(x => x.Id == rolloutId);
        var desired = await RequestAsync((ControlDesiredStateBuilder x) =>
            x.BuildAsync(rollout, property, CancellationToken.None));
        Assert.That(desired, Has.Count.EqualTo(50));

        var created = await Task.WhenAll(desired.Select(control => RequestAsync((ControlTaskCreator x) =>
            x.CreateAsync(rollout, control, run.RunId, 1, CancellationToken.None))));

        Assert.That(created.Select(x => x.Created), Is.All.True);
        // Fifty scopes at once leave up to fifty idle pooled connections per database (plugin, items planning, SDK),
        // which is the container's whole max_connections: hand them back before reading, so this test and the next
        // one's set-up can connect.
        await MySqlConnector.MySqlConnection.ClearAllPoolsAsync();
        var form = await CheckListOfAsync(template);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var links = await db.ControlTaskLinks.Where(x => x.PropertyId == property).ToListAsync();
        Assert.That(links, Has.Count.EqualTo(50));
        Assert.That(links.Select(x => x.AreaRulePlanningId), Is.Unique);
        Assert.That(links.Select(x => x.AreaRulePlanningId), Has.None.EqualTo(0));
        var places = await db.PropertyLocations.Where(x => x.PropertyId == property)
            .ToDictionaryAsync(x => x.Id, x => x.Name);
        var tasks = await db.AreaRulePlannings.Where(x => x.PropertyId == property)
            .Select(x => new
            {
                x.Id, x.AreaRule.EformId,
                Name = x.AreaRule.AreaRuleTranslations.Where(t => t.LanguageId == DanishLanguageId)
                    .Select(t => t.Name).Single()
            })
            .ToDictionaryAsync(x => x.Id);
        Assert.That(tasks, Has.Count.EqualTo(50));
        foreach (var link in links)
        {
            var task = tasks[link.AreaRulePlanningId];
            Assert.That(task.EformId, Is.EqualTo(form));
            Assert.That(task.Name, Is.EqualTo($"Gyllebeholder – {places[link.PropertyLocationId!.Value]}"));
            Assert.That(link.WrittenName, Is.EqualTo(task.Name));
        }
    }

    [Test]
    public async Task ParallelCalendarCreate_IsNotMixedUp()
    {
        var property = await SeedPropertyAsync("Blandet");
        var group = await SeedWorkerTagAsync("Blandingshold", property, SiteId);
        for (var i = 1; i <= 10; i++)
        {
            await PlaceAsync(property, PropertyLocationKind.Stable, $"Stald {i:00}");
        }

        var template = await TemplateAsync("Staldkontrol", new SeedField("Temperatur", FieldFrequencyUnit.Week, 1));
        var rolloutId = await CreateRolloutAsync(NewRollout(
            await SetWithAsync("Blandingssæt", (template, ControlAppliesTo.EachStable)), group, property));
        var run = await StartRunAsync(rolloutId);
        var ordinaryForm = await CreateFormAsync("Almindeligt skema", "Note");

        var rolloutTask = RunPropertyAsync(rolloutId, run.RunId, property);
        var calendarTasks = Enumerable.Range(1, 3).Select(i => RequestAsync((IBackendConfigurationCalendarService x) =>
            x.CreateTask(new CalendarTaskCreateRequestModel
            {
                PropertyId = property, FolderId = FolderOf(property),
                Translates = [new CommonTranslationsModel { LanguageId = DanishLanguageId, Name = $"Almindelig {i}", Description = "" }],
                EformId = ordinaryForm, StartDate = NextOnOrAfterToday(DayOfWeek.Monday), RepeatType = 2,
                RepeatEvery = 1, Status = 1, Sites = [SiteId], ComplianceEnabled = true, StartHour = 9, Duration = 1
            }))).ToList();
        var result = await rolloutTask;
        var calendar = await Task.WhenAll(calendarTasks);

        Assert.That(result.Model.New, Is.EqualTo(10), string.Join("; ", result.Model.Messages));
        Assert.That(calendar.Select(x => x.Success), Is.All.True);
        var form = await CheckListOfAsync(template);
        await using var db = CreateFreshBackendConfigurationDbContext();
        foreach (var created in calendar)
        {
            Assert.That(await db.AreaRulePlannings.Where(x => x.Id == created.Model).Select(x => x.AreaRule.EformId)
                .SingleAsync(), Is.EqualTo(ordinaryForm), "the calendar's id is its own task");
        }

        var linked = await db.ControlTaskLinks.Where(x => x.PropertyId == property)
            .Select(x => x.AreaRulePlanningId).ToListAsync();
        Assert.That(linked, Has.Count.EqualTo(10));
        Assert.That(linked, Is.Unique);
        Assert.That(await db.AreaRulePlannings.Where(x => linked.Contains(x.Id)).Select(x => x.AreaRule.EformId)
            .ToListAsync(), Is.All.EqualTo(form), "every link points at a control task");
        Assert.That(linked.Intersect(calendar.Select(x => x.Model)), Is.Empty);
    }

    [Test]
    public async Task RunProperty_TwoConcurrentRequests_OneTaskPerKey()
    {
        var property = await SeedPropertyAsync("Tofaner");
        var group = await SeedWorkerTagAsync("Tofanehold", property, SiteId);
        for (var i = 1; i <= 8; i++)
        {
            await PlaceAsync(property, PropertyLocationKind.Room, $"Rum {i}");
        }

        var room = await TemplateAsync("Rumkontrol", new SeedField("Temperatur", FieldFrequencyUnit.Week, 1));
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler", FieldFrequencyUnit.Week, 1));
        var rolloutId = await CreateRolloutAsync(NewRollout(await SetWithAsync("Tofanesæt",
            (water, ControlAppliesTo.Property), (room, ControlAppliesTo.EachRoom)), group, property));
        var run = await StartRunAsync(rolloutId);

        var results = await Task.WhenAll(
            RunPropertyAsync(rolloutId, run.RunId, property), RunPropertyAsync(rolloutId, run.RunId, property));

        Assert.That(results.Select(x => x.Model.Failed), Is.All.Zero,
            string.Join("; ", results.SelectMany(x => x.Model.Messages)));
        Assert.That(results.Sum(x => x.Model.New), Is.EqualTo(9));
        Assert.That(results.Sum(x => x.Model.Unchanged), Is.EqualTo(9), "the loser reports the winner's controls Unchanged");
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(room)), Has.Count.EqualTo(8));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(water)), Has.Count.EqualTo(1));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlTaskLinks.CountAsync(x => x.PropertyId == property), Is.EqualTo(9));
        var counts = await db.ControlRolloutRuns.Where(x => x.Id == run.RunId)
            .Select(x => new { x.New, x.Unchanged, x.Failed }).SingleAsync();
        Assert.That((counts.New, counts.Unchanged, counts.Failed), Is.EqualTo((9, 9, 0)));
    }
}
