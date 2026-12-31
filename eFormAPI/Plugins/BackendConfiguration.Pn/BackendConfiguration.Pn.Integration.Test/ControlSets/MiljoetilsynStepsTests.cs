#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Services.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// E4: Miljøtilsyn steps 2 and 3 and the run of the setup. Step 2 makes stall sections (open stables with the
/// Compliance module) and ticks the per-section task on them; step 3 chooses a checklist per task for all
/// (ControlRolloutTemplates) and per property ("Afviger", on the property's element row); a tank's checklist follows its
/// type and is never chosen. The run makes the controls from that setup: the property's choice, else the one for all,
/// else the set row's own, keyed on the set row's own template.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class MiljoetilsynStepsTests : ComplianceRolloutRerunTestBase
{
    private static int _next;

    private sealed record Folders(int ControlPlan, int Technology, int Tanks);

    private sealed record Seeded(int SetId, int WaterRow, int SlurryRow, int TankRow, int Water, int Slurry, int OpenTank,
        int Alternative, int Other);

    private Folders? _folders;
    private Seeded _s = null!;

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<ITailBiteAreaGuard, TailBiteAreaGuard>();
        services.AddTransient<ITailBitePropertyLock, TailBitePropertyLock>();
        services.AddTransient<SharedLocationService>();
        MiljoetilsynRegistrations.Add(services);
    }

    /// <summary>The part 3 set-up (base class) deletes rollouts and set rows; the setup rows that point at them go first.</summary>
    [TearDown]
    public async Task ForgetTheSetup()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlSetupElements.ExecuteDeleteAsync();
    }

    /// <summary>
    /// Microting's locked Miljøtilsyn as the publisher leaves it: Vandsystem in Kontrolplan (Property), Gylleudslusning
    /// in Miljøteknologi (EachSelectedStable) and the open-tank checklist in Gyllebeholdere (EachOpenTank); plus two
    /// tenant checklists a task can use instead.
    /// </summary>
    [SetUp]
    public async Task SeedMiljoetilsyn()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        _folders ??= await SeedFoldersAsync(db);
        var n = Interlocked.Increment(ref _next);
        var water = await LockedAsync(db, $"Vandsystem {n}", _folders.ControlPlan);
        var slurry = await LockedAsync(db, $"Gylleudslusning {n}", _folders.Technology);
        var openTank = await LockedAsync(db, $"Gyllebeholder flydelag {n}", _folders.Tanks);
        var alternative = await WeeklyTemplateAsync($"Eget vandtjek {n}");
        var other = await WeeklyTemplateAsync($"Andet tjek {n}");

        var set = new ControlSet
        {
            Name = "Miljøtilsyn", IsLocked = true, SourceKey = MiljoetilsynSetupService.SetSourceKey, SourceVersion = 1
        };
        await set.Create(db);
        _s = new Seeded(set.Id, await RowAsync(db, set.Id, water, ControlAppliesTo.Property, 1),
            await RowAsync(db, set.Id, slurry, ControlAppliesTo.EachSelectedStable, 2),
            await RowAsync(db, set.Id, openTank, ControlAppliesTo.EachOpenTank, 3), water, slurry, openTank,
            alternative, other);
    }

    private static async Task<Folders> SeedFoldersAsync(Microting.EformBackendConfigurationBase.Infrastructure.Data.BackendConfigurationPnDbContext db)
    {
        var root = new ControlFolder
        {
            Name = "Miljøtilsyn", IsLocked = true, SourceKey = MiljoetilsynSetupService.SetSourceKey, SortOrder = 0
        };
        await root.Create(db);
        async Task<int> Child(string name, string key, int sortOrder)
        {
            var folder = new ControlFolder { Name = name, ParentId = root.Id, IsLocked = true, SourceKey = key, SortOrder = sortOrder };
            await folder.Create(db);
            return folder.Id;
        }

        return new Folders(await Child("Kontrolplan", "kontrolplan", 1), await Child("Miljøteknologi", "miljoeteknologi", 2),
            await Child("Gyllebeholdere", "gyllebeholdere", 3));
    }

    /// <summary>A weekly checklist moved into a locked Miljøtilsyn folder.</summary>
    private async Task<int> LockedAsync(Microting.EformBackendConfigurationBase.Infrastructure.Data.BackendConfigurationPnDbContext db,
        string name, int folderId)
    {
        var id = await WeeklyTemplateAsync(name);
        await db.ControlTemplates.Where(x => x.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.ControlFolderId, folderId).SetProperty(x => x.IsLocked, true));
        return id;
    }

    private static async Task<int> RowAsync(Microting.EformBackendConfigurationBase.Infrastructure.Data.BackendConfigurationPnDbContext db,
        int setId, int templateId, ControlAppliesTo appliesTo, int sortOrder)
    {
        var row = new ControlSetTemplate
        {
            ControlSetId = setId, ControlTemplateId = templateId, AppliesTo = appliesTo, SortOrder = sortOrder
        };
        await row.Create(db);
        return row.Id;
    }

    // ------------------------------------------------------------------ helpers

    private Task<T> StepsAsync<T>(Func<MiljoetilsynSetupService, Task<T>> call) => RequestAsync(call);

    private async Task<int> PropertyAsync() =>
        await SeedPropertyAsync($"Miljø E4 {Interlocked.Increment(ref _next)} {Guid.NewGuid():N}"[..24]);

    /// <summary>Step 1: the ticks of the property.</summary>
    private async Task StepOneAsync(int propertyId, params int[] elementIds)
    {
        var saved = await StepsAsync(x => x.SaveSetupAsync(new MiljoetilsynSetupSaveModel
        {
            Properties = [new MiljoetilsynPropertySave { PropertyId = propertyId, ElementIds = elementIds.ToList() }]
        }));
        Assert.That(saved.Success, Is.True, saved.Message);
    }

    private async Task<List<int>> SectionsAsync(int propertyId, string name, int count, int? stableId = null, bool on = true)
    {
        var made = await StepsAsync(x => x.CreateSectionsAsync(propertyId,
            new MiljoetilsynSectionsCreateModel { Count = count, Name = name, StableId = stableId, IsOn = on }));
        Assert.That(made.Success, Is.True, made.Message);
        return made.Model;
    }

    private async Task<int> SaveTemplatesAsync(int[] propertyIds, MiljoetilsynTemplateChoice[]? forAll = null,
        params MiljoetilsynPropertyChoicesSave[] perProperty)
    {
        var saved = await StepsAsync(x => x.SaveTemplatesAsync(new MiljoetilsynTemplatesSaveModel
        {
            PropertyIds = propertyIds.ToList(), ForAll = forAll?.ToList(), Properties = perProperty.ToList()
        }));
        Assert.That(saved.Success, Is.True, saved.Message);
        return saved.Model;
    }

    private static MiljoetilsynTemplateChoice Choice(int setTemplateId, int? templateId = null, bool none = false) =>
        new() { SetTemplateId = setTemplateId, ControlTemplateId = templateId, NoTemplate = none };

    private async Task<List<ControlTaskLink>> LinksAsync(int propertyId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed)
            .OrderBy(x => x.Id).ToListAsync();
    }

    private static async Task<(int Status, IReadOnlyList<string> Keys)> RefusalAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (ComplianceRequestException e)
        {
            return (e.StatusCode, e.ErrorKeys);
        }

        Assert.Fail("expected a refusal");
        return default;
    }

    // ------------------------------------------------------------------ step 2

    [TestCase(new string[0], "Afsnit", 1)]
    [TestCase(new[] { "Afsnit 1", "afsnit 7", "Afsnit 3x", "Andet 9" }, "Afsnit", 8)]
    [TestCase(new[] { "Farestald afsnit 2" }, "Farestald afsnit", 3)]
    public void NextSectionNumber_GoesOnAfterTheHighestTaken(string[] taken, string name, int expected) =>
        Assert.That(MiljoetilsynSetupService.NextSectionNumber(taken, name), Is.EqualTo(expected));

    [Test]
    public void ResolveSectionNames_NamesPath_CollapsesDuplicates_SkipsTaken()
    {
        var names = MiljoetilsynSetupService.ResolveSectionNames(
            new MiljoetilsynSectionsCreateModel { Names = [" Klima 1", "klima 1", "Klima 2", "Klima 3", " "] },
            ["Klima 2 "]);
        Assert.That(names, Is.EqualTo(new[] { "Klima 1", "Klima 3" }));
    }

    [Test]
    public void ResolveSectionNames_CountPath_GoesOnAfterTheHighest() =>
        Assert.That(MiljoetilsynSetupService.ResolveSectionNames(
            new MiljoetilsynSectionsCreateModel { Count = 2, Name = "Afsnit" }, ["Afsnit 4"]),
            Is.EqualTo(new[] { "Afsnit 5", "Afsnit 6" }));

    [Test]
    public void ResolveSectionNames_RefusesEmptyTooManyAndTooLong()
    {
        var empty = Assert.Throws<ComplianceRequestException>(() => MiljoetilsynSetupService.ResolveSectionNames(
            new MiljoetilsynSectionsCreateModel { Names = [" ", ""] }, []))!;
        var many = Assert.Throws<ComplianceRequestException>(() => MiljoetilsynSetupService.ResolveSectionNames(
            new MiljoetilsynSectionsCreateModel { Names = Enumerable.Range(1, 101).Select(n => $"Klima {n}").ToList() }, []))!;
        var tooLong = Assert.Throws<ComplianceRequestException>(() => MiljoetilsynSetupService.ResolveSectionNames(
            new MiljoetilsynSectionsCreateModel { Names = [new string('x', 241)] }, []))!;
        Assert.Multiple(() =>
        {
            Assert.That(empty.ErrorKeys, Is.EqualTo(new[] { MiljoetilsynErrors.SectionCountInvalid }));
            Assert.That(many.ErrorKeys, Is.EqualTo(new[] { MiljoetilsynErrors.SectionCountInvalid }));
            Assert.That(tooLong.ErrorKeys, Is.Not.Empty);
        });
    }

    [Test]
    public async Task Templates_TasksCarryTheirArea_OptionsTheirFolderAndPoints()
    {
        var propertyId = await PropertyAsync();
        await StepOneAsync(propertyId, _s.WaterRow, _s.SlurryRow);
        var view = (await StepsAsync(x => x.GetTemplatesAsync([propertyId]))).Model;
        var water = view.Options.Single(x => x.Id == _s.Water);
        Assert.Multiple(() =>
        {
            Assert.That(view.Tasks.Select(x => (x.Group, x.IsTechnology)),
                Is.EqualTo(new[] { ("Kontrolplan", false), ("Miljøteknologi", true) }));
            Assert.That(water.Folder, Is.EqualTo("Miljøtilsyn › Kontrolplan"));
            Assert.That(water.Points, Is.Not.Null);
            Assert.That(view.Options.Single(x => x.Id == _s.Alternative).Folder, Is.Null);
        });
    }

    [Test]
    public async Task Sections_CreateMany_InAStable_NumbersGoOn_AndTheTaskIsOnForThem()
    {
        var propertyId = await PropertyAsync();
        await StepOneAsync(propertyId, _s.WaterRow, _s.SlurryRow);
        var stable = await PlaceAsync(propertyId, PropertyLocationKind.Stable, "Farestald");

        var first = await SectionsAsync(propertyId, "Farestald afsnit", 2, stable);
        var more = await SectionsAsync(propertyId, "Farestald afsnit", 2, stable, on: false);

        var model = (await StepsAsync(x => x.GetSectionsAsync([propertyId]))).Model;
        var property = model.Properties.Single();
        Assert.Multiple(() =>
        {
            Assert.That(model.SectionElements.Select(x => x.SetTemplateId), Is.EqualTo(new[] { _s.SlurryRow }));
            Assert.That(property.Stables.Select(x => x.Name), Is.EqualTo(new[] { "Farestald" }));
            Assert.That(property.Sections.Select(x => (x.Name, x.StableName, x.IsOn)), Is.EqualTo(new[]
            {
                ("Farestald afsnit 1", (string?)"Farestald", true), ("Farestald afsnit 2", "Farestald", true),
                ("Farestald afsnit 3", "Farestald", false), ("Farestald afsnit 4", "Farestald", false)
            }));
            Assert.That(property.Sections.Select(x => x.Id), Is.EqualTo(first.Concat(more)));
        });
    }

    [Test]
    public async Task Sections_OnlyPropertiesWithThePerSectionTask_AreInStepTwo()
    {
        var with = await PropertyAsync();
        var without = await PropertyAsync();
        await StepOneAsync(with, _s.SlurryRow);
        await StepOneAsync(without, _s.WaterRow);

        var model = (await StepsAsync(x => x.GetSectionsAsync([with, without]))).Model;

        Assert.Multiple(() =>
        {
            Assert.That(model.Properties.Select(x => x.PropertyId), Is.EqualTo(new[] { with }));
            Assert.That(model.Without, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Sections_Save_UntickedLoseTheTask_AndASectionOfAnotherPropertyIsRefused()
    {
        var propertyId = await PropertyAsync();
        var other = await PropertyAsync();
        await StepOneAsync(propertyId, _s.SlurryRow);
        var sections = await SectionsAsync(propertyId, "Afsnit", 3);
        var foreign = await PlaceAsync(other, PropertyLocationKind.Stable, "Fremmed");

        var saved = await StepsAsync(x => x.SaveSectionsAsync(new MiljoetilsynSectionsSaveModel
        {
            Properties = [new MiljoetilsynPropertySectionsSave { PropertyId = propertyId, SectionIds = [sections[1]] }]
        }));
        var refusal = await RefusalAsync(() => StepsAsync(x => x.SaveSectionsAsync(new MiljoetilsynSectionsSaveModel
        {
            Properties = [new MiljoetilsynPropertySectionsSave { PropertyId = propertyId, SectionIds = [foreign] }]
        })));

        var model = (await StepsAsync(x => x.GetSectionsAsync([propertyId]))).Model;
        Assert.Multiple(() =>
        {
            Assert.That(saved.Success, Is.True, saved.Message);
            Assert.That(model.Properties.Single().Sections.Select(x => x.IsOn), Is.EqualTo(new[] { false, true, false }));
            Assert.That(refusal, Is.EqualTo((404, (IReadOnlyList<string>)new[] { MiljoetilsynErrors.SectionNotFound })));
        });
    }

    [Test]
    public async Task Sections_ATickedSectionThatGetsSectionsInside_LosesTheTaskOnSave_AndIsNotDeletedByX()
    {
        var propertyId = await PropertyAsync();
        await StepOneAsync(propertyId, _s.SlurryRow);
        var stable = (await SectionsAsync(propertyId, "Slagtesvinestald", 1)).Single();
        var inside = await SectionsAsync(propertyId, "Slagtesvin afsnit", 2, stable);

        var saved = await StepsAsync(x => x.SaveSectionsAsync(new MiljoetilsynSectionsSaveModel
        {
            Properties = [new MiljoetilsynPropertySectionsSave { PropertyId = propertyId, SectionIds = inside }]
        }));
        var deleted = await StepsAsync(x => x.DeleteSectionAsync(stable));

        await using var db = CreateFreshBackendConfigurationDbContext();
        var live = await db.ControlSetupElements.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.LocationKey != 0 && x.WorkflowState != Removed)
            .Select(x => x.LocationKey).OrderBy(x => x).ToListAsync();
        var area = await db.PropertyLocations.AsNoTracking().SingleAsync(x => x.Id == stable);
        Assert.Multiple(() =>
        {
            Assert.That((saved.Success, deleted.Success), Is.EqualTo((true, true)), saved.Message + deleted.Message);
            Assert.That(live, Is.EqualTo(inside.OrderBy(x => x)), "the former section no longer has the task");
            Assert.That((area.WorkflowState != Removed, area.ClosedAt), Is.EqualTo((true, (DateTime?)null)),
                "a stable with sections inside is left as it is");
        });
    }

    [Test]
    public async Task Sections_CountOutOfRange_IsRefused()
    {
        var propertyId = await PropertyAsync();
        var refusal = await RefusalAsync(() => StepsAsync(x => x.CreateSectionsAsync(propertyId,
            new MiljoetilsynSectionsCreateModel { Count = 0, Name = "Afsnit" })));
        Assert.That(refusal, Is.EqualTo((400, (IReadOnlyList<string>)new[] { MiljoetilsynErrors.SectionCountInvalid })));
    }

    [Test]
    public async Task DeleteSection_WithoutAControl_DeletesIt_WithOne_ClosesItAndKeepsTheControl()
    {
        var propertyId = await PropertyAsync();
        await StepOneAsync(propertyId, _s.SlurryRow);
        var sections = await SectionsAsync(propertyId, "Afsnit", 2);
        var rolloutId = await SaveTemplatesAsync([propertyId]);
        var result = await RunAgainAsync(rolloutId, propertyId);
        Assert.That((result.New, result.Failed), Is.EqualTo((2, 0)), string.Join("; ", result.Messages));
        var fresh = (await SectionsAsync(propertyId, "Afsnit", 1, on: false)).Single();

        var deleted = await StepsAsync(x => x.DeleteSectionAsync(fresh));
        var closed = await StepsAsync(x => x.DeleteSectionAsync(sections[0]));

        await using var db = CreateFreshBackendConfigurationDbContext();
        var areas = await db.PropertyLocations.AsNoTracking().Where(x => x.Id == fresh || x.Id == sections[0])
            .ToDictionaryAsync(x => x.Id);
        var link = await db.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.LocationKey == sections[0]);
        Assert.Multiple(async () =>
        {
            Assert.That((deleted.Success, closed.Success), Is.EqualTo((true, true)), deleted.Message + closed.Message);
            Assert.That(areas[fresh].WorkflowState, Is.EqualTo(Removed));
            Assert.That((areas[sections[0]].WorkflowState != Removed, areas[sections[0]].ClosedAt != null),
                Is.EqualTo((true, true)), "closed, not deleted");
            Assert.That((link.WorkflowState != Removed, link.State), Is.EqualTo((true, ControlState.Closed)),
                "the control's history stays");
            Assert.That(await db.ControlSetupElements.AnyAsync(x => x.LocationKey == sections[0]
                && x.WorkflowState != Removed), Is.False, "no further control there");
        });
    }

    // ------------------------------------------------------------------ step 3 and the run

    [Test]
    public async Task Run_PropertyChoice_BeforeTheChoiceForAll_BeforeTheRowsOwn_KeyedOnTheRowsOwnTemplate()
    {
        var standard = await PropertyAsync();
        var differs = await PropertyAsync();
        var plain = await PropertyAsync();
        await StepOneAsync(standard, _s.WaterRow);
        await StepOneAsync(differs, _s.WaterRow);
        await StepOneAsync(plain, _s.WaterRow, _s.SlurryRow);
        var sections = await SectionsAsync(plain, "Afsnit", 2);

        var rolloutId = await SaveTemplatesAsync([standard, differs, plain], [Choice(_s.WaterRow, _s.Alternative)],
            new MiljoetilsynPropertyChoicesSave { PropertyId = differs, Choices = [Choice(_s.WaterRow, _s.Other)] },
            new MiljoetilsynPropertyChoicesSave { PropertyId = plain, Choices = [Choice(_s.WaterRow, _s.Water)] });
        foreach (var property in new[] { standard, differs, plain })
        {
            var result = await RunAgainAsync(rolloutId, property);
            Assert.That(result.Failed, Is.Zero, string.Join("; ", result.Messages));
        }

        var view = (await StepsAsync(x => x.GetTemplatesAsync([standard, differs, plain]))).Model;
        var (alternativeForm, otherForm, waterForm, slurryForm) = (await CheckListOfAsync(_s.Alternative),
            await CheckListOfAsync(_s.Other), await CheckListOfAsync(_s.Water), await CheckListOfAsync(_s.Slurry));
        var plainLinks = await LinksAsync(plain);
        Assert.Multiple(async () =>
        {
            Assert.That((await LinksAsync(standard)).Select(x => (x.ControlTemplateId, x.WrittenCheckListId)),
                Is.EqualTo(new[] { (_s.Water, alternativeForm) }), "the choice for all");
            Assert.That((await LinksAsync(differs)).Select(x => (x.ControlTemplateId, x.WrittenCheckListId)),
                Is.EqualTo(new[] { (_s.Water, otherForm) }), "Afviger");
            Assert.That(plainLinks.Select(x => (x.ControlTemplateId, x.LocationKey, x.WrittenCheckListId)), Is.EqualTo(new[]
            {
                (_s.Water, 0, waterForm), (_s.Slurry, sections[0], slurryForm), (_s.Slurry, sections[1], slurryForm)
            }), "the row's own chosen on the property; one control per ticked section");
            Assert.That(plainLinks[1].WrittenName, Does.StartWith("Gylleudslusning").And.EndWith(": Afsnit 1"));
            Assert.That(plainLinks[0].WrittenName, Does.StartWith("Kontrol af vandsystem"));
            Assert.That(view.Tasks.Select(x => (x.SetTemplateId, x.ControlTemplateId, x.PerSection)),
                Is.EqualTo(new[] { (_s.WaterRow, (int?)_s.Alternative, false), (_s.SlurryRow, null, true) }));
            Assert.That(view.Properties.Single(x => x.PropertyId == differs).Choices.Single().ControlTemplateId,
                Is.EqualTo(_s.Other));
            Assert.That(view.Properties.Single(x => x.PropertyId == plain).SectionCount, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task Run_NoTemplate_ForAllOrOnTheProperty_MakesNoControl()
    {
        var first = await PropertyAsync();
        var second = await PropertyAsync();
        await StepOneAsync(first, _s.WaterRow, _s.SlurryRow);
        await StepOneAsync(second, _s.WaterRow);
        await SectionsAsync(first, "Afsnit", 1);

        var rolloutId = await SaveTemplatesAsync([first, second], [Choice(_s.SlurryRow, none: true)],
            new MiljoetilsynPropertyChoicesSave { PropertyId = second, Choices = [Choice(_s.WaterRow, none: true)] });
        await RunAgainAsync(rolloutId, first);
        await RunAgainAsync(rolloutId, second);

        Assert.Multiple(async () =>
        {
            Assert.That((await LinksAsync(first)).Select(x => x.ControlTemplateId), Is.EqualTo(new[] { _s.Water }));
            Assert.That(await LinksAsync(second), Is.Empty);
        });
    }

    [Test]
    public async Task Run_AChangedChoice_IsAFormChangeOnTheSameControl()
    {
        var propertyId = await PropertyAsync();
        await StepOneAsync(propertyId, _s.WaterRow);
        var rolloutId = await SaveTemplatesAsync([propertyId]);
        await RunAgainAsync(rolloutId, propertyId);
        var before = (await LinksAsync(propertyId)).Single();

        await SaveTemplatesAsync([propertyId], [Choice(_s.WaterRow, _s.Alternative)]);
        var result = await RunAgainAsync(rolloutId, propertyId);

        var after = (await LinksAsync(propertyId)).Single();
        Assert.Multiple(async () =>
        {
            Assert.That((result.Changed, result.New, result.Failed), Is.EqualTo((1, 0, 0)), string.Join("; ", result.Messages));
            Assert.That(after.Id, Is.EqualTo(before.Id));
            Assert.That(after.WrittenCheckListId, Is.EqualTo(await CheckListOfAsync(_s.Alternative)));
        });
    }

    [Test]
    public async Task Templates_ATankTask_IsRefused_ForAllAndOnAProperty_AndWritesNothing()
    {
        var propertyId = await PropertyAsync();
        await StepOneAsync(propertyId, _s.WaterRow);
        var before = await CountRowsAsync("ControlRolloutTemplates");

        var forAll = await RefusalAsync(() => StepsAsync(x => x.SaveTemplatesAsync(new MiljoetilsynTemplatesSaveModel
        {
            PropertyIds = [propertyId], ForAll = [Choice(_s.TankRow, _s.Alternative)]
        })));
        var onProperty = await RefusalAsync(() => StepsAsync(x => x.SaveTemplatesAsync(new MiljoetilsynTemplatesSaveModel
        {
            PropertyIds = [propertyId],
            Properties = [new MiljoetilsynPropertyChoicesSave { PropertyId = propertyId, Choices = [Choice(_s.TankRow, none: true)] }]
        })));
        var notScheduled = await RefusalAsync(() => StepsAsync(x => x.SaveTemplatesAsync(new MiljoetilsynTemplatesSaveModel
        {
            PropertyIds = [propertyId], ForAll = [Choice(_s.WaterRow, 987654)]
        })));

        Assert.Multiple(async () =>
        {
            Assert.That(forAll, Is.EqualTo((400, (IReadOnlyList<string>)new[] { MiljoetilsynErrors.TankTemplateFixed })));
            Assert.That(onProperty, Is.EqualTo((400, (IReadOnlyList<string>)new[] { MiljoetilsynErrors.TankTemplateFixed })));
            Assert.That(notScheduled, Is.EqualTo((400, (IReadOnlyList<string>)new[] { MiljoetilsynErrors.TemplateInvalid })));
            Assert.That(await CountRowsAsync("ControlRolloutTemplates"), Is.EqualTo(before));
        });
    }

    [Test]
    public async Task Run_APropertyNeverSetUpInTheSteps_IsBuiltAsBefore_EvenWithATank()
    {
        var propertyId = await PropertyAsync();
        await TankAsync(propertyId, "Nord", isOpen: true);

        var rolloutId = await SaveTemplatesAsync([propertyId]);
        var result = await RunAgainAsync(rolloutId, propertyId);

        var links = await LinksAsync(propertyId);
        Assert.Multiple(() =>
        {
            Assert.That(result.Failed, Is.Zero, string.Join("; ", result.Messages));
            Assert.That(links.Select(x => (x.ControlTemplateId, x.LocationKey)), Does.Contain((_s.Water, 0)),
                "without an element row the general build makes the property's control, as before E4");
        });
    }

    [Test]
    public async Task Sections_Save_WithNoPropertyWithThePerSectionTask_IsANoOp()
    {
        var propertyId = await PropertyAsync();
        await StepOneAsync(propertyId, _s.WaterRow);
        var before = await CountRowsAsync("ControlSetupElements");

        var saved = await StepsAsync(x => x.SaveSectionsAsync(new MiljoetilsynSectionsSaveModel { Properties = [] }));

        Assert.Multiple(async () =>
        {
            Assert.That(saved.Success, Is.True, saved.Message);
            Assert.That(await CountRowsAsync("ControlSetupElements"), Is.EqualTo(before));
        });
    }

    [Test]
    public async Task Run_EverythingUntickedInStepOne_MakesNoControl_NotTheGeneralOnes()
    {
        var propertyId = await PropertyAsync();
        await StepOneAsync(propertyId, _s.WaterRow);
        await StepOneAsync(propertyId);

        var rolloutId = await SaveTemplatesAsync([propertyId]);
        var result = await RunAgainAsync(rolloutId, propertyId);

        Assert.Multiple(async () =>
        {
            Assert.That(result.Failed, Is.Zero, string.Join("; ", result.Messages));
            Assert.That(await LinksAsync(propertyId), Is.Empty);
        });
    }

    [Test]
    public async Task CopyOfMiljoetilsyn_WithSectionAndTankRows_IsOnTheProperty_AndSavesInTheEditor()
    {
        var copied = await SetsAsync(x => x.CopyAsync(_s.SetId));
        Assert.That(copied.Success, Is.True, copied.Message);
        var copy = (await SetsAsync(x => x.GetAsync(copied.Model))).Model;

        var saved = await SetsAsync(x => x.ReplaceTemplatesAsync(copied.Model, copy.Templates));

        Assert.Multiple(() =>
        {
            Assert.That(copy.Templates.Select(x => (x.ControlTemplateId, x.AppliesTo)), Is.EqualTo(new[]
            {
                (_s.Water, ControlAppliesTo.Property), (_s.Slurry, ControlAppliesTo.Property),
                (_s.OpenTank, ControlAppliesTo.Property)
            }), "the Miljøtilsyn-only values (section, tank kinds) are not copied");
            Assert.That(saved.Success, Is.True, saved.Message);
        });
    }

    [Test]
    public async Task Run_TankControlsFollowTheType_AndTheTypeIsThenLocked()
    {
        var propertyId = await PropertyAsync();
        await StepOneAsync(propertyId);
        var open = await TankAsync(propertyId, "Nord", isOpen: true);
        var closed = await TankAsync(propertyId, "Syd", isOpen: false);

        var view = (await StepsAsync(x => x.GetTemplatesAsync([propertyId]))).Model;
        var rolloutId = await SaveTemplatesAsync([propertyId]);
        var result = await RunAgainAsync(rolloutId, propertyId);
        var locked = await RefusalAsync(() => StepsAsync(x => x.UpdateTankAsync(open,
            new MiljoetilsynTankSave { Id = open, Name = "Nord", IsOpen = false, HasAlarm = false })));

        var links = await LinksAsync(propertyId);
        Assert.Multiple(async () =>
        {
            Assert.That((result.New, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
            Assert.That(links.Select(x => (x.ControlTemplateId, x.LocationKey, x.WrittenName)),
                Is.EqualTo(new[] { (_s.OpenTank, open, "Kontrol af gyllebeholder Nord") }));
            Assert.That(links.Single().WrittenCheckListId, Is.EqualTo(await CheckListOfAsync(_s.OpenTank)));
            Assert.That(view.Properties.Single().Tanks.Select(x => (x.Id, x.TemplateName != null)),
                Is.EqualTo(new[] { (open, true), (closed, false) }), "a type without a row has no checklist");
            Assert.That(locked, Is.EqualTo((400, (IReadOnlyList<string>)new[] { MiljoetilsynErrors.TankTypeLocked })));
        });
    }

    [Test]
    public async Task Run_TheGroupIsMiljoeteamWhereItHasMembers_ElseNone()
    {
        var withTeam = await PropertyAsync();
        var withoutTeam = await PropertyAsync();
        // A site of its own: the fixture's site works on every property made here.
        var member = await SeedSiteAsync("Miljø medlem", withTeam);
        var team = await SeedWorkerTagAsync(" miljøteam ", withTeam, member);
        await StepOneAsync(withTeam, _s.WaterRow);
        await StepOneAsync(withoutTeam, _s.WaterRow);

        var rolloutId = await SaveTemplatesAsync([withTeam, withoutTeam]);
        await RunAgainAsync(rolloutId, withTeam);
        await RunAgainAsync(rolloutId, withoutTeam);

        Assert.Multiple(async () =>
        {
            Assert.That((await LinksAsync(withTeam)).Single().WrittenWorkerTagId, Is.EqualTo(team));
            Assert.That((await LinksAsync(withoutTeam)).Single().WrittenWorkerTagId, Is.Zero);
            Assert.That((await LinksAsync(withTeam)).Single().PlannedStartDate, Is.Null, "no planned start date");
        });
    }

    private async Task<int> TankAsync(int propertyId, string name, bool isOpen)
    {
        var created = await StepsAsync(x => x.CreateTankAsync(propertyId,
            new MiljoetilsynTankCreateModel { Name = name, IsOpen = isOpen, HasAlarm = false }));
        Assert.That(created.Success, Is.True, created.Message);
        return created.Model;
    }
}
