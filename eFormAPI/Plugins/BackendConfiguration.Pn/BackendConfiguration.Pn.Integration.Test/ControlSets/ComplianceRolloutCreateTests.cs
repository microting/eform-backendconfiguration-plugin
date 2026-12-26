#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.Json;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// A rollout of a control set to properties (p3s3), with the module switched on: the dialog's refusals, the preview
/// that writes nothing, and one request per property that makes each control an inactive compliance task for the
/// chosen group, without twins and without machine translation. The fixture's database is shared by its tests, so
/// every test works on properties of its own.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceRolloutCreateTests : ComplianceRolloutTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private static async Task<IReadOnlyList<string>> ErrorKeysOfAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (ComplianceRequestException e)
        {
            return e.ErrorKeys;
        }

        Assert.Fail("expected a refusal");
        return [];
    }

    private static string Danish(string key)
    {
        var assembly = typeof(EformBackendConfigurationPlugin).Assembly;
        var name = assembly.GetManifestResourceNames().Single(x => x.EndsWith("localization.json"));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var json = JsonDocument.Parse(stream);
        return json.RootElement.EnumerateArray()
            .Single(x => x.GetProperty("Key").GetString() == key)
            .GetProperty("LocalizedValue").GetProperty("da").GetString()!;
    }

    /// <summary>A property with the tenant's worker in a group of its own; returns the property and the group.</summary>
    private async Task<(int Property, int Group)> PropertyWithGroupAsync(string name)
    {
        var property = await SeedPropertyAsync(name);
        var group = await SeedWorkerTagAsync($"Hold {name}", property, SiteId);
        return (property, group);
    }

    private async Task<int> WaterTemplateAsync(string name = "Vandsystem") =>
        await TemplateAsync(name, new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Week, 1));

    // ------------------------------------------------------------------ the dialog

    [Test]
    public async Task CreateRollout_PastStartDate_Refused()
    {
        var (property, group) = await PropertyWithGroupAsync("Fortid");
        var setId = await SetWithAsync("Fortidssæt", (await WaterTemplateAsync(), ControlAppliesTo.Property));
        var model = NewRollout(setId, group, property);
        model.DefaultStartDate = DateTime.UtcNow.Date.AddDays(-1);

        Assert.That(await StatusOfAsync(() => RolloutsAsync(x => x.CreateAsync(model))), Is.EqualTo(400));
        Assert.That(await ErrorKeysOfAsync(() => RolloutsAsync(x => x.CreateAsync(model))),
            Does.Contain(ComplianceRolloutErrors.StartDateInPast));
        Assert.That(Danish(ComplianceRolloutErrors.StartDateInPast), Is.EqualTo("Startdatoen må ikke ligge før i dag"));
        Assert.That(await CountRowsAsync("ControlRollouts"), Is.Zero, "nothing is written");

        model.DefaultStartDate = DateTime.UtcNow.Date;
        var rolloutId = await CreateRolloutAsync(model);
        model.DefaultStartDate = DateTime.UtcNow.Date.AddDays(-3);
        Assert.That(await ErrorKeysOfAsync(() => RolloutsAsync(x => x.UpdateAsync(rolloutId, model))),
            Does.Contain(ComplianceRolloutErrors.StartDateInPast));
        var stored = (await RolloutsAsync(x => x.GetAsync(rolloutId))).Model;
        Assert.That(stored.DefaultStartDate, Is.EqualTo(DateTime.UtcNow.Date), "the refused update wrote nothing");
    }

    [Test]
    public async Task CreateRollout_GroupHourAndLength_Validated()
    {
        var (property, group) = await PropertyWithGroupAsync("Felter");
        var setId = await SetWithAsync("Feltsæt", (await WaterTemplateAsync(), ControlAppliesTo.Property));

        var noGroup = NewRollout(setId, 0, property);
        Assert.That(await ErrorKeysOfAsync(() => RolloutsAsync(x => x.CreateAsync(noGroup))),
            Does.Contain(ComplianceRolloutErrors.GroupRequired));
        var ownGroup = NewRollout(setId, 0, property);
        ownGroup.Properties[0].WorkerTagId = group;
        var badHour = NewRollout(setId, group, property);
        badHour.StartHour = 24;
        var badLength = NewRollout(setId, group, property);
        badLength.Duration = 0;
        var noProperties = NewRollout(setId, group);

        Assert.That(await ErrorKeysOfAsync(() => RolloutsAsync(x => x.CreateAsync(badHour))),
            Does.Contain(ComplianceRolloutErrors.StartHourInvalid));
        Assert.That(await ErrorKeysOfAsync(() => RolloutsAsync(x => x.CreateAsync(badLength))),
            Does.Contain(ComplianceRolloutErrors.DurationInvalid));
        Assert.That(await ErrorKeysOfAsync(() => RolloutsAsync(x => x.CreateAsync(noProperties))),
            Does.Contain(ComplianceRolloutErrors.PropertiesRequired));
        Assert.That(await CountRowsAsync("ControlRollouts"), Is.Zero);

        var id = await CreateRolloutAsync(ownGroup);
        var got = (await RolloutsAsync(x => x.GetAsync(id))).Model;
        Assert.That(got.Properties.Single().WorkerTagId, Is.EqualTo(group), "a group of the property's own is enough");
        Assert.That(got.Properties.Single().GroupHasMembers, Is.True);
        Assert.That(got.Properties.Single().PropertyName, Is.EqualTo("Felter"));
    }

    // ------------------------------------------------------------------ preview

    [Test]
    public async Task Preview_WritesNothing_ListsNewPerPropertyTemplateAndPlace()
    {
        var (property, group) = await PropertyWithGroupAsync("Forhåndsvisning");
        var tank1 = await PlaceAsync(property, PropertyLocationKind.Outdoor, "Tank 1");
        var tank2 = await PlaceAsync(property, PropertyLocationKind.Outdoor, "Tank 2");
        await PlaceAsync(property, PropertyLocationKind.Stable, "Stald 1");
        var water = await WaterTemplateAsync();
        var slurry = await TemplateAsync("Gyllebeholder", new SeedField("Flydelag", FieldFrequencyUnit.Month, 1));
        var setId = await SetWithAsync("Visningssæt",
            (water, ControlAppliesTo.Property), (slurry, ControlAppliesTo.EachOutdoor));
        var rolloutId = await CreateRolloutAsync(NewRollout(setId, group, property));
        var tasksBefore = await CountRowsAsync("AreaRulePlannings");

        var preview = await RolloutsAsync(x => x.PreviewAsync(rolloutId));

        Assert.That(preview.Success, Is.True, preview.Message);
        Assert.That(preview.Model.Select(x => (x.Name, x.ControlTemplateId, x.PropertyLocationId, x.Change)),
            Is.EqualTo(new (string, int, int?, ControlChange?)[]
            {
                ("Vandsystem", water, null, ControlChange.New),
                ("Gyllebeholder – Tank 1", slurry, tank1, ControlChange.New),
                ("Gyllebeholder – Tank 2", slurry, tank2, ControlChange.New)
            }));
        Assert.That(preview.Model.Select(x => x.PropertyId), Is.All.EqualTo(property));
        Assert.That(preview.Model.Select(x => x.PropertyName), Is.All.EqualTo("Forhåndsvisning"));
        Assert.That(preview.Model.Select(x => x.SkippedReason), Is.All.Null);
        Assert.That(preview.Model[0].Details, Does.Contain("Hver uge"));
        Assert.That(preview.Model[1].Details, Does.Contain("Hver måned"));
        Assert.That(await CountRowsAsync("ControlTaskLinks"), Is.Zero);
        Assert.That(await CountRowsAsync("ControlRolloutRuns"), Is.Zero);
        Assert.That(await CountRowsAsync("AreaRulePlannings"), Is.EqualTo(tasksBefore));
    }

    [Test]
    public async Task Preview_SecondRolloutSameTemplate_Skipped_FindesAlleredeVia()
    {
        var (property, group) = await PropertyWithGroupAsync("Andengang");
        var water = await WaterTemplateAsync();
        var first = NewRollout(await SetWithAsync("Første sæt", (water, ControlAppliesTo.Property)), group, property);
        first.Name = "Udrulning A";
        var firstId = await CreateRolloutAsync(first);
        var firstRun = await StartRunAsync(firstId);
        Assert.That((await RunPropertyAsync(firstId, firstRun.RunId, property)).Model.New, Is.EqualTo(1));

        var second = NewRollout(await SetWithAsync("Andet sæt", (water, ControlAppliesTo.Property)), group, property);
        second.Name = "Udrulning B";
        var secondId = await CreateRolloutAsync(second);
        var preview = (await RolloutsAsync(x => x.PreviewAsync(secondId))).Model;

        Assert.That(preview, Has.Count.EqualTo(1));
        Assert.That(preview[0].Change, Is.Null);
        Assert.That(preview[0].SkippedReason, Is.EqualTo("findes allerede via Udrulning A"));

        var run = await StartRunAsync(secondId);
        var result = (await RunPropertyAsync(secondId, run.RunId, property)).Model;
        Assert.That((result.New, result.Skipped, result.Failed), Is.EqualTo((0, 1, 0)));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(water)), Has.Count.EqualTo(1),
            "one control per property, template and place");
    }

    [Test]
    public async Task Preview_TemplateAllNever_Skipped_IngenFelterVises()
    {
        var (property, group) = await PropertyWithGroupAsync("Aldrig");
        var never = await TemplateAsync("Aldrig vist", new SeedField("Skjult", FieldFrequencyUnit.Never));
        var rolloutId = await CreateRolloutAsync(
            NewRollout(await SetWithAsync("Aldrigsæt", (never, ControlAppliesTo.Property)), group, property));

        var preview = (await RolloutsAsync(x => x.PreviewAsync(rolloutId))).Model;

        Assert.That(preview.Single().SkippedReason, Is.EqualTo("Ingen felter vises"));
        Assert.That(preview.Single().Change, Is.Null);
        var run = await StartRunAsync(rolloutId);
        var result = (await RunPropertyAsync(rolloutId, run.RunId, property)).Model;
        Assert.That((result.New, result.Skipped, result.Failed), Is.EqualTo((0, 1, 0)));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(never)), Is.Empty);
    }

    // ------------------------------------------------------------------ one property

    [Test]
    public async Task RunProperty_CreatesInactiveComplianceTask_WithGroupCalendarConfigAndWeekday()
    {
        var (property, group) = await PropertyWithGroupAsync("Opretter");
        var water = await WaterTemplateAsync();
        var model = NewRollout(await SetWithAsync("Opretsæt", (water, ControlAppliesTo.Property)), group, property);
        var start = NextOnOrAfterToday(DayOfWeek.Wednesday);
        model.DefaultStartDate = start;
        var rolloutId = await CreateRolloutAsync(model);
        var run = await StartRunAsync(rolloutId);

        var result = await RunPropertyAsync(rolloutId, run.RunId, property);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That((result.Model.New, result.Model.Unchanged, result.Model.Failed), Is.EqualTo((1, 0, 0)));
        var form = await CheckListOfAsync(water);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var link = await db.ControlTaskLinks.SingleAsync(x => x.PropertyId == property);
        var arp = await db.AreaRulePlannings.Include(x => x.AreaRule).SingleAsync(x => x.Id == link.AreaRulePlanningId);
        await using var ip = CreateFreshItemsPlanningDbContext();
        var planning = await ip.Plannings.SingleAsync(x => x.Id == arp.ItemPlanningId);
        Assert.Multiple(async () =>
        {
            Assert.That((link.ControlRolloutId, link.ControlTemplateId, link.LocationKey, link.PropertyLocationId),
                Is.EqualTo((rolloutId, water, 0, (int?)null)));
            Assert.That((link.Part, link.Generation, link.State, link.LastChange),
                Is.EqualTo((ControlTaskPart.Main, 1, ControlState.NotStarted, ControlChange.New)));
            Assert.That(link.ItemPlanningId, Is.EqualTo(arp.ItemPlanningId));
            Assert.That((link.WrittenCheckListId, link.WrittenName, link.WrittenRepeatType, link.WrittenRepeatEvery,
                link.WrittenWorkerTagId), Is.EqualTo((form, "Vandsystem", 2, 1, group)));
            Assert.That(link.LastRunId, Is.EqualTo(run.RunId));
            Assert.That(link.PendingChange, Is.Null);

            Assert.That(arp.Status, Is.False, "inactive");
            Assert.That(arp.ComplianceEnabled, Is.True);
            Assert.That(arp.AreaRule.ComplianceEnabled, Is.True);
            Assert.That(arp.AreaRule.CreatedInGuide, Is.True);
            Assert.That(arp.AreaRule.EformId, Is.EqualTo(form));
            Assert.That(arp.FolderId, Is.EqualTo(FolderOf(property)));
            Assert.That(arp.StartDate, Is.EqualTo(start));
            Assert.That(arp.DayOfWeek, Is.EqualTo((int)DayOfWeek.Wednesday));
            Assert.That(planning.DayOfWeek, Is.EqualTo(DayOfWeek.Wednesday));
            Assert.That(planning.Enabled, Is.False);
            Assert.That(await ip.PlanningSites.CountAsync(x => x.PlanningId == planning.Id), Is.Zero, "no explicit sites");
            Assert.That(await db.PlanningSites.CountAsync(x => x.AreaRulePlanningsId == arp.Id), Is.Zero);
            Assert.That(await db.AreaRulePlanningWorkerTags.Where(x => x.AreaRulePlanningId == arp.Id)
                .Select(x => x.TagId).ToListAsync(), Is.EqualTo(new[] { group }));
            var config = await db.CalendarConfigurations.SingleAsync(x => x.AreaRulePlanningId == arp.Id);
            Assert.That((config.BoardId, config.StartHour, config.Duration, config.Color),
                Is.EqualTo(((int?)null, 7.5, 2.0, (string?)null)));
        });
    }

    [Test]
    public async Task RunProperty_RepeatFromMostFrequentField()
    {
        var (property, group) = await PropertyWithGroupAsync("Rytme");
        var template = await TemplateAsync("Rytmekontrol",
            new SeedField("Månedlig", FieldFrequencyUnit.Month, 1), new SeedField("Hver anden uge", FieldFrequencyUnit.Week, 2));
        var rolloutId = await CreateRolloutAsync(
            NewRollout(await SetWithAsync("Rytmesæt", (template, ControlAppliesTo.Property)), group, property));
        var run = await StartRunAsync(rolloutId);

        Assert.That((await RunPropertyAsync(rolloutId, run.RunId, property)).Model.New, Is.EqualTo(1));

        var arpId = (await TasksOfFormAsync(property, await CheckListOfAsync(template))).Single();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var arp = await db.AreaRulePlannings.SingleAsync(x => x.Id == arpId);
        await using var ip = CreateFreshItemsPlanningDbContext();
        var planning = await ip.Plannings.SingleAsync(x => x.Id == arp.ItemPlanningId);
        Assert.That((arp.RepeatType, arp.RepeatEvery), Is.EqualTo(((int?)2, 2)));
        Assert.That(planning.RepeatType, Is.EqualTo(Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType.Week));
        Assert.That(planning.RepeatEvery, Is.EqualTo(2));
    }

    [Test]
    public async Task RunProperty_EveryNDaysField_DailyEveryN()
    {
        var (property, group) = await PropertyWithGroupAsync("Dagrytme");
        var template = await TemplateAsync("Dagkontrol",
            new SeedField("Ugentlig", FieldFrequencyUnit.Week, 1), new SeedField("Hver 3. dag", FieldFrequencyUnit.Day, 3));
        var rolloutId = await CreateRolloutAsync(
            NewRollout(await SetWithAsync("Dagsæt", (template, ControlAppliesTo.Property)), group, property));
        var run = await StartRunAsync(rolloutId);

        Assert.That((await RunPropertyAsync(rolloutId, run.RunId, property)).Model.New, Is.EqualTo(1));

        var arpId = (await TasksOfFormAsync(property, await CheckListOfAsync(template))).Single();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var arp = await db.AreaRulePlannings.SingleAsync(x => x.Id == arpId);
        var link = await db.ControlTaskLinks.SingleAsync(x => x.AreaRulePlanningId == arpId);
        await using var ip = CreateFreshItemsPlanningDbContext();
        var planning = await ip.Plannings.SingleAsync(x => x.Id == arp.ItemPlanningId);
        Assert.That((arp.RepeatType, arp.RepeatEvery), Is.EqualTo(((int?)1, 3)));
        Assert.That((link.WrittenRepeatType, link.WrittenRepeatEvery), Is.EqualTo((1, 3)));
        Assert.That(planning.RepeatType, Is.EqualTo(Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType.Day));
        Assert.That(planning.RepeatEvery, Is.EqualTo(3));
    }

    [Test]
    public async Task RunProperty_NoTranslationCalls()
    {
        var (property, group) = await PropertyWithGroupAsync("Oversæt");
        await PlaceAsync(property, PropertyLocationKind.Room, "Rum 1");
        var template = await TemplateAsync("Rumkontrol", new SeedField("Temperatur", FieldFrequencyUnit.Week, 1));
        var rolloutId = await CreateRolloutAsync(
            NewRollout(await SetWithAsync("Oversætsæt", (template, ControlAppliesTo.EachRoom)), group, property));
        var run = await StartRunAsync(rolloutId);
        Translator.ClearReceivedCalls();

        Assert.That((await RunPropertyAsync(rolloutId, run.RunId, property)).Model.New, Is.EqualTo(1));

        Assert.That(Translator.ReceivedCalls().Where(x => x.GetMethodInfo().Name == nameof(Translator.TranslateText)),
            Is.Empty);
        var activeLanguages = await MicrotingDbContext!.Languages.Where(x => x.IsActive).Select(x => x.Id).ToListAsync();
        var arpId = (await TasksOfFormAsync(property, await CheckListOfAsync(template))).Single();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var names = await db.AreaRuleTranslations
            .Where(x => x.AreaRule.AreaRulesPlannings.Any(p => p.Id == arpId))
            .Select(x => new { x.LanguageId, x.Name }).ToListAsync();
        Assert.That(names.Select(x => x.LanguageId), Is.EquivalentTo(activeLanguages), "a name in every active language");
        Assert.That(names.Single(x => x.LanguageId == DanishLanguageId).Name, Is.EqualTo("Rumkontrol – Rum 1"));
    }

    [Test]
    public async Task RunProperty_PropertyWithoutLogbookFolder_CreatesIt()
    {
        // The tenant's own property has no "00. Logbøger" area link yet.
        var group = await SeedWorkerTagAsync("Hold uden mappe", PropertyId, SiteId);
        var template = await WaterTemplateAsync("Mappekontrol");
        var rolloutId = await CreateRolloutAsync(
            NewRollout(await SetWithAsync("Mappesæt", (template, ControlAppliesTo.Property)), group, PropertyId));
        await using (var before = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await before.ProperyAreaFolders.CountAsync(x => x.AreaProperty.PropertyId == PropertyId
                && x.WorkflowState != Removed), Is.Zero);
        }

        var run = await StartRunAsync(rolloutId);
        var result = await RunPropertyAsync(rolloutId, run.RunId, PropertyId);

        Assert.That(result.Model.New, Is.EqualTo(1), string.Join("; ", result.Model.Messages));
        await using var db = CreateFreshBackendConfigurationDbContext();
        var folder = await db.ProperyAreaFolders
            .Where(x => x.AreaProperty.PropertyId == PropertyId && x.WorkflowState != Removed
                        && x.AreaProperty.Area.AreaTranslations.Any(t => t.Name == "00. Logbøger"))
            .Select(x => x.FolderId).SingleAsync();
        var arpId = (await TasksOfFormAsync(PropertyId, await CheckListOfAsync(template))).Single();
        Assert.That(await db.AreaRulePlannings.Where(x => x.Id == arpId).Select(x => x.FolderId).SingleAsync(),
            Is.EqualTo(folder));
    }

    [Test]
    public async Task RunProperty_Twice_CreatesNothingNew()
    {
        var (property, group) = await PropertyWithGroupAsync("Toganger");
        await PlaceAsync(property, PropertyLocationKind.Outdoor, "Tank 1");
        await PlaceAsync(property, PropertyLocationKind.Outdoor, "Tank 2");
        var water = await WaterTemplateAsync();
        var slurry = await TemplateAsync("Gyllebeholder", new SeedField("Flydelag", FieldFrequencyUnit.Month, 1));
        var rolloutId = await CreateRolloutAsync(NewRollout(await SetWithAsync("Togangssæt",
            (water, ControlAppliesTo.Property), (slurry, ControlAppliesTo.EachOutdoor)), group, property));
        var run = await StartRunAsync(rolloutId);

        var first = (await RunPropertyAsync(rolloutId, run.RunId, property)).Model;
        var second = (await RunPropertyAsync(rolloutId, run.RunId, property)).Model;
        var again = await StartRunAsync(rolloutId);
        var third = (await RunPropertyAsync(rolloutId, again.RunId, property)).Model;

        Assert.That((first.New, first.Unchanged), Is.EqualTo((3, 0)));
        Assert.That((second.New, second.Unchanged), Is.EqualTo((0, 3)));
        Assert.That((third.New, third.Unchanged), Is.EqualTo((0, 3)));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(water)), Has.Count.EqualTo(1));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(slurry)), Has.Count.EqualTo(2));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlTaskLinks.CountAsync(x => x.PropertyId == property), Is.EqualTo(3));
        var counts = await db.ControlRolloutRuns.Where(x => x.Id == run.RunId)
            .Select(x => new { x.New, x.Unchanged }).SingleAsync();
        Assert.That((counts.New, counts.Unchanged), Is.EqualTo((3, 3)), "both requests are added to the run");
    }

    [Test]
    public async Task RunProperty_GroupWithoutMembers_Refused_NothingCreated()
    {
        var property = await SeedPropertyAsync("Tomhold");
        var empty = await SeedWorkerTagAsync("Tomt hold", property);
        var water = await WaterTemplateAsync();
        var rolloutId = await CreateRolloutAsync(
            NewRollout(await SetWithAsync("Tomholdsæt", (water, ControlAppliesTo.Property)), empty, property));
        Assert.That((await RolloutsAsync(x => x.CheckGroupAsync(empty, [property]))).Model,
            Is.EqualTo(new[] { property }));
        Assert.That((await RolloutsAsync(x => x.GetAsync(rolloutId))).Model.Properties.Single().GroupHasMembers,
            Is.False);
        var run = await StartRunAsync(rolloutId);

        var result = await RunPropertyAsync(rolloutId, run.RunId, property);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Model.Failed, Is.EqualTo(1));
        Assert.That(result.Model.New, Is.Zero);
        Assert.That(result.Model.Messages, Does.Contain("Gruppen har ingen medarbejdere på ejendommen"));
        Assert.That(Danish(ComplianceRolloutErrors.GroupHasNoMembers),
            Is.EqualTo("Gruppen har ingen medarbejdere på ejendommen"));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(water)), Is.Empty);
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlTaskLinks.CountAsync(x => x.PropertyId == property), Is.Zero);
        Assert.That(await db.ControlRolloutRuns.Where(x => x.Id == run.RunId).Select(x => x.Failed).SingleAsync(),
            Is.EqualTo(1));
    }

    [Test]
    public async Task RunProperty_GroupLostMembersSinceDialog_RefusedAndNextPropertyRuns()
    {
        var first = await SeedPropertyAsync("Ager");
        var second = await SeedPropertyAsync("Bakke");
        var group = await SeedWorkerTagAsync("Fælles hold", first, SiteId);
        var water = await WaterTemplateAsync();
        var rolloutId = await CreateRolloutAsync(
            NewRollout(await SetWithAsync("Mistetsæt", (water, ControlAppliesTo.Property)), group, first, second));
        Assert.That((await RolloutsAsync(x => x.CheckGroupAsync(group, [first, second]))).Model, Is.Empty,
            "the dialog saw members on both");

        // The worker leaves the first property after the dialog.
        await using (var bc = CreateFreshBackendConfigurationDbContext())
        {
            await bc.PropertyWorkers.Where(x => x.PropertyId == first && x.WorkerId == SiteId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
        }

        var run = await StartRunAsync(rolloutId);
        Assert.That(run.PropertyIds, Is.EqualTo(new[] { first, second }));
        var refused = await RunPropertyAsync(rolloutId, run.RunId, first);
        var ran = await RunPropertyAsync(rolloutId, run.RunId, second);

        Assert.That(refused.Success, Is.False);
        Assert.That(refused.Model.Messages, Does.Contain("Gruppen har ingen medarbejdere på ejendommen"));
        Assert.That(ran.Success, Is.True, ran.Message);
        Assert.That(ran.Model.New, Is.EqualTo(1));
        var form = await CheckListOfAsync(water);
        Assert.That(await TasksOfFormAsync(first, form), Is.Empty);
        Assert.That(await TasksOfFormAsync(second, form), Has.Count.EqualTo(1));
        await using var db = CreateFreshBackendConfigurationDbContext();
        var counts = await db.ControlRolloutRuns.Where(x => x.Id == run.RunId)
            .Select(x => new { x.New, x.Failed, x.FinishedAt }).SingleAsync();
        Assert.That((counts.New, counts.Failed), Is.EqualTo((1, 1)));
        Assert.That(counts.FinishedAt, Is.Not.Null);
    }

    [Test]
    public async Task RunProperty_SwitchTurnedOffMidRun_StopsAtNextProperty()
    {
        var first = await SeedPropertyAsync("Først");
        var second = await SeedPropertyAsync("Sidst");
        var group = await SeedWorkerTagAsync("Skiftehold", first, SiteId);
        var water = await WaterTemplateAsync();
        var rolloutId = await CreateRolloutAsync(
            NewRollout(await SetWithAsync("Skiftesæt", (water, ControlAppliesTo.Property)), group, first, second));
        var run = await StartRunAsync(rolloutId);
        Assert.That((await RunPropertyAsync(rolloutId, run.RunId, first)).Model.New, Is.EqualTo(1));

        await SwitchOffAsync();

        Assert.That(await StatusOfAsync(() => RunPropertyAsync(rolloutId, run.RunId, second)), Is.EqualTo(404));
        var form = await CheckListOfAsync(water);
        Assert.That(await TasksOfFormAsync(second, form), Is.Empty);
        Assert.That(await TasksOfFormAsync(first, form), Has.Count.EqualTo(1));
        Assert.That(await StatusOfAsync(() => RolloutsAsync(x => x.StartRunAsync(rolloutId))), Is.EqualTo(404));
        Assert.That(await StatusOfAsync(() => RolloutsAsync(x => x.PreviewAsync(rolloutId))), Is.EqualTo(404));
    }

    [Test]
    public async Task RunProperty_WizardFails_LinkKeptWithMessage_CountedFailed()
    {
        var (property, group) = await PropertyWithGroupAsync("Fejl");
        var water = await WaterTemplateAsync();
        var rolloutId = await CreateRolloutAsync(
            NewRollout(await SetWithAsync("Fejlsæt", (water, ControlAppliesTo.Property)), group, property));
        var run = await StartRunAsync(rolloutId);
        WizardFails = true;

        var result = (await RunPropertyAsync(rolloutId, run.RunId, property)).Model;

        Assert.That((result.New, result.Failed), Is.EqualTo((0, 1)));
        Assert.That(result.Messages, Has.Some.Contains("Opgaven kunne ikke oprettes"));
        await using var db = CreateFreshBackendConfigurationDbContext();
        var link = await db.ControlTaskLinks.SingleAsync(x => x.PropertyId == property);
        Assert.That(link.AreaRulePlanningId, Is.Zero);
        Assert.That(link.PendingChange, Is.EqualTo("Opgaven kunne ikke oprettes"));
        Assert.That(link.LastChange, Is.EqualTo(ControlChange.New));
        Assert.That(link.WorkflowState, Is.Not.EqualTo(Removed), "kept for the next run to adopt");
        Assert.That(await db.ControlRolloutRuns.Where(x => x.Id == run.RunId).Select(x => x.Failed).SingleAsync(),
            Is.EqualTo(1));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(water)), Is.Empty);
    }

    // ------------------------------------------------------------------ runs

    [Test]
    public async Task StartRun_NumbersRunsAndSetsLastRunId()
    {
        var (property, group) = await PropertyWithGroupAsync("Nummer");
        var rolloutId = await CreateRolloutAsync(NewRollout(
            await SetWithAsync("Nummersæt", (await WaterTemplateAsync(), ControlAppliesTo.Property)), group, property));

        var first = await StartRunAsync(rolloutId);
        var second = await StartRunAsync(rolloutId);

        Assert.That((first.RunNumber, second.RunNumber), Is.EqualTo((1, 2)));
        Assert.That(second.PropertyIds, Is.EqualTo(new[] { property }));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlRollouts.Where(x => x.Id == rolloutId).Select(x => x.LastRunId).SingleAsync(),
            Is.EqualTo(second.RunId));
        var listed = (await RolloutsAsync(x => x.ListAsync())).Model.Single(x => x.Id == rolloutId);
        Assert.That((listed.Name, listed.SetName, listed.PropertyCount), Is.EqualTo(("Udrulning", "Nummersæt", 1)));
        Assert.That(listed.LastRun?.RunId, Is.EqualTo(second.RunId));
        Assert.That(listed.LastRun?.RunNumber, Is.EqualTo(2));
    }

    [Test]
    public async Task LastPropertySetsFinishedAt()
    {
        var first = await SeedPropertyAsync("Afslut A");
        var second = await SeedPropertyAsync("Afslut B");
        var group = await SeedWorkerTagAsync("Afslutningshold", first, SiteId);
        var rolloutId = await CreateRolloutAsync(NewRollout(
            await SetWithAsync("Afslutsæt", (await WaterTemplateAsync(), ControlAppliesTo.Property)), group, second,
            first));
        var run = await StartRunAsync(rolloutId);
        Assert.That(run.PropertyIds, Is.EqualTo(new[] { first, second }), "run order is by property name");

        async Task<DateTime?> FinishedAtAsync()
        {
            await using var db = CreateFreshBackendConfigurationDbContext();
            return await db.ControlRolloutRuns.Where(x => x.Id == run.RunId).Select(x => x.FinishedAt).SingleAsync();
        }

        await RunPropertyAsync(rolloutId, run.RunId, first);
        Assert.That(await FinishedAtAsync(), Is.Null);
        await RunPropertyAsync(rolloutId, run.RunId, second);
        Assert.That(await FinishedAtAsync(), Is.Not.Null);
    }

    [Test]
    public async Task RunProperty_PropertyNotInRollout_Refused()
    {
        var (property, group) = await PropertyWithGroupAsync("Indenfor");
        var outside = await SeedPropertyAsync("Udenfor");
        var rolloutId = await CreateRolloutAsync(NewRollout(
            await SetWithAsync("Udenforsæt", (await WaterTemplateAsync(), ControlAppliesTo.Property)), group, property));
        var run = await StartRunAsync(rolloutId);

        Assert.That(await StatusOfAsync(() => RunPropertyAsync(rolloutId, run.RunId, outside)), Is.EqualTo(404));
        Assert.That(await StatusOfAsync(() => RunPropertyAsync(rolloutId, run.RunId + 1000, property)), Is.EqualTo(404));
    }
}
