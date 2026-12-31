#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// E3: "Egenkontrol › Program › Miljøtilsyn", the property list and step 1. An element is a row of the locked
/// Miljøtilsyn set, grouped by its template's folder; a tick is a live ControlSetupElements row; a tank is a shared
/// outdoor area with a PropertyTanks row, closed and reopened through the shared areas so its history stays. The old
/// "03. Flydelag" tanks are only read. Nothing here runs the rollout. Every test seeds its own property; the set is
/// seeded once per fixture database.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class MiljoetilsynSetupTests : SharedAreasTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private sealed record Seeded(int SetId, int ControlPlanRow, int TechnologyRow, int TankRow);

    private Seeded? _seeded;

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<ITailBiteAreaGuard, TailBiteAreaGuard>();
        services.AddTransient<ITailBitePropertyLock, TailBitePropertyLock>();
        services.AddTransient<SharedLocationService>();
        MiljoetilsynRegistrations.Add(services);
    }

    [SetUp]
    public async Task ModuleOn()
    {
        await SwitchOnAsync();
        _seeded ??= await SeedMiljoetilsynAsync();
    }

    private Task<T> SetupAsync<T>(Func<MiljoetilsynSetupService, Task<T>> call) => RequestAsync(call);

    // ------------------------------------------------------------------ seeding

    /// <summary>
    /// The locked set as the publisher leaves it: folders Miljøtilsyn › Kontrolplan and › Miljøteknologi and
    /// › Gyllebeholdere, a template in each, and the rows Vandsystem (Property), Gylleudslusning (EachSelectedStable)
    /// and the open-tank row (EachOpenTank), which is no element.
    /// </summary>
    private async Task<Seeded> SeedMiljoetilsynAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var existing = await db.ControlSets.FirstOrDefaultAsync(x => x.SourceKey == MiljoetilsynSetupService.SetSourceKey);
        if (existing != null)
        {
            var rows = await db.ControlSetTemplates.Where(x => x.ControlSetId == existing.Id).OrderBy(x => x.SortOrder)
                .Select(x => x.Id).ToListAsync();
            return new Seeded(existing.Id, rows[0], rows[1], rows[2]);
        }

        var root = new ControlFolder { Name = "Miljøtilsyn", IsLocked = true, SourceKey = MiljoetilsynSetupService.SetSourceKey, SortOrder = 0 };
        await root.Create(db);
        var plan = new ControlFolder { Name = "Kontrolplan", ParentId = root.Id, IsLocked = true, SourceKey = "kontrolplan", SortOrder = 1 };
        await plan.Create(db);
        var technology = new ControlFolder
        {
            Name = "Miljøteknologi", ParentId = root.Id, IsLocked = true, SourceKey = "miljoeteknologi", SortOrder = 2
        };
        await technology.Create(db);
        var tanks = new ControlFolder
        {
            Name = "Gyllebeholdere", ParentId = root.Id, IsLocked = true, SourceKey = "gyllebeholdere", SortOrder = 3
        };
        await tanks.Create(db);

        var set = new ControlSet { Name = "Miljøtilsyn", IsLocked = true, SourceKey = MiljoetilsynSetupService.SetSourceKey, SourceVersion = 1 };
        await set.Create(db);
        var planRow = await RowAsync(db, set.Id, await LockedTemplateAsync(db, "Vandsystem", plan.Id), ControlAppliesTo.Property, 1);
        var technologyRow = await RowAsync(db, set.Id, await LockedTemplateAsync(db, "Gylleudslusning", technology.Id),
            ControlAppliesTo.EachSelectedStable, 2);
        var tankRow = await RowAsync(db, set.Id, await LockedTemplateAsync(db, "Åben gyllebeholder", tanks.Id),
            ControlAppliesTo.EachOpenTank, 3);
        return new Seeded(set.Id, planRow, technologyRow, tankRow);
    }

    private async Task<int> LockedTemplateAsync(BackendConfigurationPnDbContext db,
        string name, int folderId)
    {
        var template = new ControlTemplate
        {
            CheckListId = await CreateFormAsync(name, "Punkt"), ControlFolderId = folderId,
            Type = ControlTemplateType.ScheduledControl, IsLocked = true, SourceKey = name.ToLowerInvariant()
        };
        await template.Create(db);
        return template.Id;
    }

    private static async Task<int> RowAsync(BackendConfigurationPnDbContext db,
        int setId, int templateId, ControlAppliesTo appliesTo, int sortOrder)
    {
        var row = new ControlSetTemplate
        {
            ControlSetId = setId, ControlTemplateId = templateId, AppliesTo = appliesTo, SortOrder = sortOrder
        };
        await row.Create(db);
        return row.Id;
    }

    private async Task<int> NewPropertyAsync() => await SeedPropertyAsync($"Miljøgården {Guid.NewGuid():N}"[..24]);

    private async Task<int?> RolloutIdAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlRollouts.Where(x => x.ControlSetId == _seeded!.SetId && x.WorkflowState != Removed)
            .Select(x => (int?)x.Id).SingleOrDefaultAsync();
    }

    private async Task SaveAsync(int propertyId, params int[] elementIds)
    {
        var saved = await SetupAsync(x => x.SaveSetupAsync(new MiljoetilsynSetupSaveModel
        {
            Properties = [new MiljoetilsynPropertySave { PropertyId = propertyId, ElementIds = elementIds.ToList() }]
        }));
        Assert.That(saved.Success, Is.True, saved.Message);
    }

    private async Task<int> NewTankAsync(int propertyId, string name, bool isOpen = true, bool hasAlarm = false)
    {
        var created = await SetupAsync(x => x.CreateTankAsync(propertyId,
            new MiljoetilsynTankCreateModel { Name = name, IsOpen = isOpen, HasAlarm = hasAlarm }));
        Assert.That(created.Success, Is.True, created.Message);
        return created.Model;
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

    // ------------------------------------------------------------------ step 1

    [Test]
    public async Task GetSetup_GroupsTheSetRowsByFolder_WithoutTheTankRows()
    {
        var propertyId = await NewPropertyAsync();

        var setup = await SetupAsync(x => x.GetSetupAsync([propertyId]));

        Assert.That(setup.Success, Is.True, setup.Message);
        Assert.Multiple(() =>
        {
            Assert.That(setup.Model.Groups.Select(g => g.Name), Is.EqualTo(new[] { "Kontrolplan", "Miljøteknologi" }));
            Assert.That(setup.Model.Groups.SelectMany(g => g.Elements).Select(e => (e.SetTemplateId, e.Name)),
                Is.EqualTo(new[] { (_seeded!.ControlPlanRow, "Vandsystem"), (_seeded.TechnologyRow, "Gylleudslusning") }));
            Assert.That(setup.Model.Properties.Single().PropertyId, Is.EqualTo(propertyId));
            Assert.That(setup.Model.Properties.Single().ElementIds, Is.Empty);
            Assert.That(setup.Model.Properties.Single().Tanks, Is.Empty);
        });
    }

    /// <summary>The retired general Fodersystem row (a set row whose template has the SourceKey "fodersystem").</summary>
    private async Task<int> LegacyRowAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var existing = await (from row in db.ControlSetTemplates
                              join template in db.ControlTemplates on row.ControlTemplateId equals template.Id
                              where row.ControlSetId == _seeded!.SetId && template.SourceKey == "fodersystem"
                              select (int?)row.Id).FirstOrDefaultAsync();
        if (existing is { } id)
        {
            return id;
        }

        var folder = await db.ControlFolders.FirstAsync(x => x.SourceKey == "kontrolplan");
        return await RowAsync(db, _seeded!.SetId, await LockedTemplateAsync(db, "Fodersystem", folder.Id),
            ControlAppliesTo.Property, 99);
    }

    [Test]
    public async Task RetiredFodersystem_IsNotOffered_ButKeptWhereTicked_AndNeverWrittenForOthers()
    {
        var legacy = await LegacyRowAsync();
        var has = await NewPropertyAsync();
        var hasNot = await NewPropertyAsync();
        var elementsOf = async (int[] ids) => (await SetupAsync(x => x.GetSetupAsync(ids))).Model;

        var before = await elementsOf([hasNot]);
        Assert.That(before.Groups.SelectMany(g => g.Elements).Select(e => e.SetTemplateId), Does.Not.Contain(legacy));

        await SaveAsync(has, _seeded!.ControlPlanRow, legacy);
        await SaveAsync(hasNot, _seeded.ControlPlanRow);
        var shown = await elementsOf([has, hasNot]);
        var element = shown.Groups.SelectMany(g => g.Elements).Single(e => e.SetTemplateId == legacy);
        Assert.Multiple(() =>
        {
            Assert.That(element.Retired, Is.True);
            Assert.That(shown.Properties.Single(p => p.PropertyId == has).ElementIds, Does.Contain(legacy));
            Assert.That(shown.Properties.Single(p => p.PropertyId == hasNot).ElementIds, Does.Not.Contain(legacy));
        });

        // Saving again keeps it where it was ticked.
        await SaveAsync(has, _seeded.ControlPlanRow, legacy);
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.Multiple(async () =>
        {
            Assert.That(await db.ControlSetupElements.CountAsync(x => x.PropertyId == has
                && x.ControlSetTemplateId == legacy && x.WorkflowState != Removed), Is.EqualTo(1));
            Assert.That(await db.ControlSetupElements.CountAsync(x => x.PropertyId == hasNot
                && x.ControlSetTemplateId == legacy), Is.Zero, "no row, not even a removed one");
        });
    }

    [Test]
    public async Task Save_WritesTheTicks_AddsThePropertyToTheSetup_AndRunsNothing()
    {
        var propertyId = await NewPropertyAsync();
        var runsBefore = await CountRowsAsync("ControlRolloutRuns");
        var linksBefore = await CountRowsAsync("ControlTaskLinks");

        await SaveAsync(propertyId, _seeded!.ControlPlanRow, _seeded.TechnologyRow);
        await SaveAsync(propertyId, _seeded.ControlPlanRow);

        var rolloutId = await RolloutIdAsync();
        Assert.That(rolloutId, Is.Not.Null, "the Miljøtilsyn setup is made on the first save");
        await using var db = CreateFreshBackendConfigurationDbContext();
        var rollout = await db.ControlRollouts.AsNoTracking().SingleAsync(x => x.Id == rolloutId);
        var elements = await db.ControlSetupElements.AsNoTracking()
            .Where(x => x.PropertyId == propertyId).OrderBy(x => x.ControlSetTemplateId).ToListAsync();
        var setup = await SetupAsync(x => x.GetSetupAsync([propertyId]));
        var list = await SetupAsync(x => x.ListPropertiesAsync());
        var row = list.Model.Items.Single(x => x.Id == propertyId);
        Assert.Multiple(async () =>
        {
            Assert.That((rollout.Name, rollout.DefaultWorkerTagId, rollout.LastRunId), Is.EqualTo(("Miljøtilsyn", 0, (int?)null)));
            Assert.That(await db.ControlRolloutProperties.AnyAsync(x => x.ControlRolloutId == rolloutId
                && x.PropertyId == propertyId && x.WorkflowState != Removed), Is.True);
            Assert.That(elements.Select(x => (x.ControlSetTemplateId, x.LocationKey, x.WorkflowState == Removed)),
                Is.EqualTo(new[] { (_seeded.ControlPlanRow, 0, false), (_seeded.TechnologyRow, 0, true) }));
            Assert.That(setup.Model.Properties.Single().ElementIds, Is.EqualTo(new[] { _seeded.ControlPlanRow }));
            Assert.That((row.ControlPlanCount, row.TechnologyCount, row.StallSectionCount, row.IsSetUp),
                Is.EqualTo((1, 0, 0, true)));
            Assert.That(await CountRowsAsync("ControlRolloutRuns"), Is.EqualTo(runsBefore), "no run");
            Assert.That(await CountRowsAsync("ControlTaskLinks"), Is.EqualTo(linksBefore), "no control");
        });
    }

    [Test]
    public async Task Save_TickedAgain_RevivesTheRemovedRow_AndASecondSaveMakesNoSecondSetup()
    {
        var first = await NewPropertyAsync();
        var second = await NewPropertyAsync();
        await SaveAsync(first, _seeded!.TechnologyRow);
        await SaveAsync(first);
        await SaveAsync(first, _seeded.TechnologyRow);
        await SaveAsync(second, _seeded.TechnologyRow);

        await using var db = CreateFreshBackendConfigurationDbContext();
        // E4: step 1 also writes the rows not ticked, removed; this test is about the ticked one.
        var element = await db.ControlSetupElements.AsNoTracking()
            .SingleAsync(x => x.PropertyId == first && x.ControlSetTemplateId == _seeded.TechnologyRow);
        Assert.Multiple(async () =>
        {
            Assert.That((element.WorkflowState, element.Version), Is.EqualTo((Constants.WorkflowStates.Created, 3)));
            Assert.That(await db.ControlRollouts.CountAsync(x => x.ControlSetId == _seeded.SetId
                && x.WorkflowState != Removed), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Save_ARowThatIsNoElement_IsRefused_AndWritesNothing()
    {
        var propertyId = await NewPropertyAsync();
        var before = await CountRowsAsync("ControlSetupElements");

        var refusal = await RefusalAsync(() => SetupAsync(x => x.SaveSetupAsync(new MiljoetilsynSetupSaveModel
        {
            Properties = [new MiljoetilsynPropertySave { PropertyId = propertyId, ElementIds = [_seeded!.TankRow] }]
        })));

        Assert.Multiple(async () =>
        {
            Assert.That(refusal, Is.EqualTo((400, (IReadOnlyList<string>)new[] { MiljoetilsynErrors.ElementInvalid })));
            Assert.That(await CountRowsAsync("ControlSetupElements"), Is.EqualTo(before));
        });
    }

    // ------------------------------------------------------------------ tanks

    [Test]
    public async Task CreateTank_MakesASharedOutdoorAreaWithTheComplianceRow_AndTheTankRow()
    {
        var propertyId = await NewPropertyAsync();

        var tankId = await NewTankAsync(propertyId, "Gyllebeholder 1", isOpen: false, hasAlarm: true);

        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = await db.PropertyLocations.AsNoTracking().Include(x => x.Modules).SingleAsync(x => x.Id == tankId);
        var tank = await db.PropertyTanks.AsNoTracking().SingleAsync(x => x.PropertyLocationId == tankId);
        var setup = await SetupAsync(x => x.GetSetupAsync([propertyId]));
        Assert.Multiple(() =>
        {
            Assert.That((area.PropertyId, area.ParentId, area.Kind, area.Name),
                Is.EqualTo((propertyId, (int?)null, PropertyLocationKind.Outdoor, "Gyllebeholder 1")));
            Assert.That(area.Modules.Where(m => m.WorkflowState != Removed).Select(m => m.Module),
                Is.EqualTo(new[] { LocationModule.Compliance }));
            Assert.That((tank.IsOpen, tank.HasAlarm), Is.EqualTo((false, true)));
            Assert.That(setup.Model.Properties.Single().Tanks.Select(t => (t.Id, t.Name, t.IsOpen, t.HasAlarm, t.HasHadControl)),
                Is.EqualTo(new[] { (tankId, "Gyllebeholder 1", false, true, false) }));
        });
    }

    [Test]
    public async Task CreateTank_TakenName_IsRefused()
    {
        var propertyId = await NewPropertyAsync();
        await NewTankAsync(propertyId, "Gyllebeholder 1");

        var refusal = await RefusalAsync(() => SetupAsync(x => x.CreateTankAsync(propertyId,
            new MiljoetilsynTankCreateModel { Name = "gyllebeholder 1" })));

        Assert.That(refusal.Status, Is.EqualTo(400));
    }

    [Test]
    public async Task CloseAndReopenTank_KeepTheAreaAndTheTankHistory()
    {
        var propertyId = await NewPropertyAsync();
        var tankId = await NewTankAsync(propertyId, "Gyllebeholder 2");

        var closed = await SetupAsync(x => x.CloseTankAsync(tankId, new MiljoetilsynTankCloseModel { Reason = " Revet ned " }));
        Assert.That(closed.Success, Is.True, closed.Message);
        var whileClosed = await SetupAsync(x => x.GetSetupAsync([propertyId]));
        var list = await SetupAsync(x => x.ListPropertiesAsync());
        var reopened = await SetupAsync(x => x.ReopenTankAsync(tankId));
        Assert.That(reopened.Success, Is.True, reopened.Message);

        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = await db.PropertyLocations.AsNoTracking().SingleAsync(x => x.Id == tankId);
        var tank = await db.PropertyTanks.AsNoTracking().SingleAsync(x => x.PropertyLocationId == tankId);
        var reasons = await db.PropertyTankVersions.AsNoTracking().Where(x => x.PropertyTankId == tank.Id)
            .OrderBy(x => x.Version).Select(x => x.ClosedReason).ToListAsync();
        Assert.Multiple(async () =>
        {
            var shown = whileClosed.Model.Properties.Single().Tanks.Single();
            Assert.That(shown.ClosedAt, Is.Not.Null);
            Assert.That(shown.ClosedReason, Is.EqualTo("Revet ned"));
            Assert.That(list.Model.Items.Single(x => x.Id == propertyId).TankCount, Is.EqualTo(0), "a closed tank is not counted");
            Assert.That((area.ClosedAt, area.WorkflowState), Is.EqualTo(((DateTime?)null, Constants.WorkflowStates.Created)));
            Assert.That(tank.ClosedReason, Is.Null);
            Assert.That(reasons, Is.EqualTo(new[] { null, "Revet ned", null }), "the versions keep the reason");
            Assert.That(await db.PropertyLocationVersions.AnyAsync(x => x.PropertyLocationId == tankId && x.ClosedAt != null),
                Is.True, "the area's versions keep the close");
        });
    }

    [Test]
    public async Task UpdateTank_TypeOfATankThatHasHadAControl_IsLocked_ItsNameIsNot()
    {
        var propertyId = await NewPropertyAsync();
        var tankId = await NewTankAsync(propertyId, "Gyllebeholder 3");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var rollout = new ControlRollout
            {
                ControlSetId = _seeded!.SetId, Name = "Anden", DefaultStartDate = DateTime.UtcNow.Date, StartHour = 7,
                Duration = 1
            };
            await rollout.Create(db);
            await new ControlTaskLink
            {
                ControlRolloutId = rollout.Id, PropertyId = propertyId, ControlTemplateId = 1, PropertyLocationId = tankId,
                LocationKey = tankId, Part = ControlTaskPart.Main, Generation = 1, State = ControlState.NotStarted,
                WrittenName = "Kontrol af gyllebeholder"
            }.Create(db);
            await rollout.Delete(db);
        }

        var refusal = await RefusalAsync(() => SetupAsync(x => x.UpdateTankAsync(tankId,
            new MiljoetilsynTankSave { Id = tankId, Name = "Gyllebeholder 3", IsOpen = false, HasAlarm = false })));
        var renamed = await SetupAsync(x => x.UpdateTankAsync(tankId,
            new MiljoetilsynTankSave { Id = tankId, Name = "Beholder nord", IsOpen = true, HasAlarm = false }));
        var setup = await SetupAsync(x => x.GetSetupAsync([propertyId]));

        Assert.Multiple(() =>
        {
            Assert.That(refusal, Is.EqualTo((400, (IReadOnlyList<string>)new[] { MiljoetilsynErrors.TankTypeLocked })));
            Assert.That(renamed.Success, Is.True, renamed.Message);
            var tank = setup.Model.Properties.Single().Tanks.Single();
            Assert.That((tank.Name, tank.IsOpen, tank.HasHadControl), Is.EqualTo(("Beholder nord", true, true)));
        });
    }

    [Test]
    public async Task Save_RenameAndTypeInOneSave_KeepsEveryTanksEdit()
    {
        var propertyId = await NewPropertyAsync();
        var first = await NewTankAsync(propertyId, "Gyllebeholder 1");
        var second = await NewTankAsync(propertyId, "Gyllebeholder 2");

        // The first tank's rename is a shared-area write; the type edits of both tanks come after it.
        var saved = await SetupAsync(x => x.SaveSetupAsync(new MiljoetilsynSetupSaveModel
        {
            Properties =
            [
                new MiljoetilsynPropertySave
                {
                    PropertyId = propertyId, ElementIds = [],
                    Tanks =
                    [
                        new MiljoetilsynTankSave { Id = first, Name = "Beholder nord", IsOpen = true, HasAlarm = true },
                        new MiljoetilsynTankSave { Id = second, Name = "Gyllebeholder 2", IsOpen = false, HasAlarm = true }
                    ]
                }
            ]
        }));
        Assert.That(saved.Success, Is.True, saved.Message);

        var tanks = (await SetupAsync(x => x.GetSetupAsync([propertyId]))).Model.Properties.Single().Tanks
            .OrderBy(x => x.Id).Select(x => (x.Name, x.IsOpen, x.HasAlarm)).ToList();
        Assert.That(tanks, Is.EqualTo(new[] { ("Beholder nord", true, true), ("Gyllebeholder 2", false, true) }));
    }

    // ------------------------------------------------------------------ old tanks (R3 A)

    [Test]
    public async Task OldTanks_AreShownReadOnly_AndNeverChanged()
    {
        var propertyId = await NewPropertyAsync();
        int ruleId, planningId;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var area = new Area { Type = AreaTypesEnum.Type2 };
            await area.Create(db);
            var rule = new AreaRule
            {
                AreaId = area.Id, PropertyId = propertyId, Type = AreaRuleT2TypesEnum.Closed, Alarm = AreaRuleT2AlarmsEnum.Yes
            };
            await rule.Create(db);
            await new AreaRuleTranslation { AreaRuleId = rule.Id, LanguageId = 1, Name = "Gammel beholder" }.Create(db);
            var running = new AreaRulePlanning
            {
                AreaRuleId = rule.Id, AreaId = area.Id, PropertyId = propertyId, Status = true,
                Type = AreaRuleT2TypesEnum.Closed, Alarm = AreaRuleT2AlarmsEnum.Yes
            };
            await running.Create(db);
            // A rule whose task is stopped is no double check and is not shown.
            var stopped = new AreaRule { AreaId = area.Id, PropertyId = propertyId, Type = AreaRuleT2TypesEnum.Open };
            await stopped.Create(db);
            await new AreaRuleTranslation { AreaRuleId = stopped.Id, LanguageId = 1, Name = "Stoppet beholder" }.Create(db);
            await new AreaRulePlanning { AreaRuleId = stopped.Id, AreaId = area.Id, PropertyId = propertyId, Status = false }
                .Create(db);
            (ruleId, planningId) = (rule.Id, running.Id);
        }

        await using var before = CreateFreshBackendConfigurationDbContext();
        var ruleBefore = await before.AreaRules.AsNoTracking().SingleAsync(x => x.Id == ruleId);
        var planningBefore = await before.AreaRulePlannings.AsNoTracking().SingleAsync(x => x.Id == planningId);

        var setup = await SetupAsync(x => x.GetSetupAsync([propertyId]));
        await SaveAsync(propertyId, _seeded!.ControlPlanRow);

        await using var after = CreateFreshBackendConfigurationDbContext();
        var ruleAfter = await after.AreaRules.AsNoTracking().SingleAsync(x => x.Id == ruleId);
        var planningAfter = await after.AreaRulePlannings.AsNoTracking().SingleAsync(x => x.Id == planningId);
        Assert.Multiple(() =>
        {
            Assert.That(setup.Model.Properties.Single().OldTanks.Select(x => (x.Name, x.IsOpen, x.HasAlarm)),
                Is.EqualTo(new[] { ("Gammel beholder", (bool?)false, (bool?)true) }));
            Assert.That(setup.Model.Properties.Single().Tanks, Is.Empty, "no Miljøtilsyn tank is made for an old one");
            Assert.That((ruleAfter.Version, ruleAfter.UpdatedAt, ruleAfter.WorkflowState),
                Is.EqualTo((ruleBefore.Version, ruleBefore.UpdatedAt, ruleBefore.WorkflowState)));
            Assert.That((planningAfter.Version, planningAfter.Status, planningAfter.UpdatedAt),
                Is.EqualTo((planningBefore.Version, planningBefore.Status, planningBefore.UpdatedAt)));
        });
    }

    // ------------------------------------------------------------------ switch off

    [Test]
    public async Task SwitchOff_EveryRouteAnswers404_WithoutRunningIt()
    {
        await SwitchOffAsync();
        var before = (await CountRowsAsync("ControlSetupElements"), await CountRowsAsync("PropertyTanks"));
        var actions = typeof(ComplianceMiljoetilsynController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.IsDefined(typeof(HttpMethodAttribute)))
            .ToList();
        Assert.Multiple(() =>
        {
            Assert.That(actions, Has.Count.EqualTo(13), "E3's 7 and E4's 6 (steps 2 and 3)");
            Assert.That(typeof(ComplianceMiljoetilsynController).GetCustomAttribute<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>()!.Roles,
                Is.EqualTo(EformRole.Admin));
        });

        foreach (var action in actions)
        {
            var (result, reached) = await RequestThroughFilterAsync(action);
            Assert.That(result, Is.InstanceOf<NotFoundResult>(), action.Name);
            Assert.That(reached, Is.False, action.Name);
        }

        Assert.That((await CountRowsAsync("ControlSetupElements"), await CountRowsAsync("PropertyTanks")), Is.EqualTo(before));
    }

    private async Task<(IActionResult? Result, bool Reached)> RequestThroughFilterAsync(MethodInfo action)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => CreateFreshBackendConfigurationDbContext());
        services.AddSingleton(Substitute.For<IBackendConfigurationLocalizationService>());
        services.AddScoped<ComplianceModuleFilter>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var actionContext = new ActionContext(httpContext, new RouteData(), new ControllerActionDescriptor
        {
            MethodInfo = action, ControllerTypeInfo = action.DeclaringType!.GetTypeInfo()
        });
        var controller = new ComplianceMiljoetilsynController(null!, Substitute.For<IBackendConfigurationLocalizationService>())
        {
            ControllerContext = new ControllerContext(actionContext)
        };
        var context = new ActionExecutingContext(actionContext, new List<IFilterMetadata>(),
            new Dictionary<string, object?>(), controller);

        var reached = false;
        await scope.ServiceProvider.GetRequiredService<ComplianceModuleFilter>().OnActionExecutionAsync(context, () =>
        {
            reached = true;
            return Task.FromResult(new ActionExecutedContext(actionContext, new List<IFilterMetadata>(), controller));
        });
        return (context.Result, reached);
    }
}
