#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.RegularExpressions;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Models.AreaRules;
using BackendConfiguration.Pn.Infrastructure.Models.PropertyAreas;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Kpis;
using BackendConfiguration.Pn.Services.BackendConfigurationAreaRulesService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;

/// <summary>
/// Compliance area types: no tenant path names an area-type table. The new Halebid's area writes (Task 0's flow),
/// Adhoc's areas, the slurry-tank area rules and the legacy "05. Halebid" seed run on recorded contexts, and none of
/// their statements names <c>AreaTypes</c>, <c>AreaTypeVersions</c>, <c>AreaTypeModules</c> or
/// <c>AreaTypeModuleVersions</c>. The column <c>AreaTypeId</c>, which every shared-area insert now names, is not a
/// table and does not count. The legacy seed needs a fresh database (its device user's site is found by name).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AreaTypesBaselineStatementTests : AreaTypesTestBase
{
    private static readonly Regex AreaTypeTable = new(
        @"(?<![A-Za-z0-9_])(AreaTypes|AreaTypeVersions|AreaTypeModules|AreaTypeModuleVersions)(?![A-Za-z0-9_])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    protected override bool ResetDatabasePerTest => true;

    [Test]
    public void TableRegex_MatchesTablesOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AreaTypeTable.IsMatch("SELECT 1 FROM `AreaTypes` AS `a`"), Is.True);
            Assert.That(AreaTypeTable.IsMatch("DELETE FROM `AreaTypeModuleVersions`"), Is.True);
            Assert.That(AreaTypeTable.IsMatch("INSERT INTO `PropertyLocations` (`AreaTypeId`, `Kind`)"), Is.False);
            Assert.That(AreaTypeTable.IsMatch("`p`.`AreaTypeId` = @p0"), Is.False);
        });
    }

    [TestCase("off")]
    [TestCase("sharedOnModuleOff")]
    public async Task NoTenantPath_NamesAreaTypeTables(string state)
    {
        await SetSwitchStateAsync(state);

        Statements.Clear();
        await HalebidAreaWritesAsync();
        AssertNoAreaTypeTable($"{state}: the Halebid area writes", expectAreaTypeIdColumn: true);

        Statements.Clear();
        await AdhocAreasAsync();
        AssertNoAreaTypeTable($"{state}: the Adhoc areas", expectAreaTypeIdColumn: false);

        Statements.Clear();
        await SlurryTankAsync();
        AssertNoAreaTypeTable($"{state}: the tank create, rename and delete", expectAreaTypeIdColumn: false);

        Statements.Clear();
        await LegacyHalebidSeedAsync();
        AssertNoAreaTypeTable($"{state}: the legacy Halebid seed", expectAreaTypeIdColumn: false);
    }

    /// <summary>
    /// There are statements, with parameters, and none names an area-type table. On a path that writes shared areas,
    /// one names the new column, which shows the recorder saw the new schema.
    /// </summary>
    private void AssertNoAreaTypeTable(string path, bool expectAreaTypeIdColumn)
    {
        var statements = Statements.All;
        Assert.Multiple(() =>
        {
            Assert.That(statements, Is.Not.Empty, $"{path} ran on the recorded context");
            Assert.That(statements.Any(x => x.Parameters.Count > 0), Is.True, $"{path}: parameters are recorded");
            if (expectAreaTypeIdColumn)
            {
                Assert.That(statements.Any(x => x.Text.Contains("`AreaTypeId`", StringComparison.Ordinal)), Is.True,
                    $"{path}: a shared-area statement names the new column");
            }

            foreach (var statement in statements)
            {
                Assert.That(AreaTypeTable.IsMatch(statement.Text), Is.False,
                    $"{path} names an area-type table: {statement}");
            }
        });
    }

    /// <summary>Task 0's flow: Halebid switched on, a stable, a pen range, rename, move to the root, delete.</summary>
    private async Task HalebidAreaWritesAsync()
    {
        var property = await SeedPropertyAsync("Staldgården");
        await new PropertyWorker
        {
            PropertyId = property, WorkerId = SiteId, TailBiteManager = true, CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(BackendConfigurationPnDbContext!);

        async Task<T> OnRecorded<T>(Func<Services.TailBite.TailBiteSetupService, Task<T>> write)
        {
            await using var db = CreateRecordedBackendConfigurationDbContext();
            return await write(TailBiteSetup(db));
        }

        await OnRecorded(async x =>
        {
            await x.EnableAsync(0, property);
            return true;
        });
        var root = await OnRecorded(async x =>
            (await x.GetTreeAsync(SiteId, property)).Locations.Single(l => l.ParentId == null).Id);
        var stable = await OnRecorded(x => x.CreateLocationAsync(SiteId, root, "Stald A"));
        var pens = await OnRecorded(x => x.CreatePenRangeAsync(SiteId, stable, "Sti ", 1, 3));
        await OnRecorded(async x =>
        {
            await x.RenameLocationAsync(SiteId, pens[0], "Sti 1 omdøbt");
            return true;
        });
        await OnRecorded(async x =>
        {
            await x.MoveLocationAsync(SiteId, pens[1], root);
            return true;
        });
        await OnRecorded(async x =>
        {
            await x.DeleteLocationAsync(SiteId, pens[2]);
            return true;
        });
    }

    /// <summary>The owner's REST calls on a property's areas: list, create, rename, delete.</summary>
    private async Task AdhocAreasAsync()
    {
        var property = await SeedPropertyAsync("Adhocgården");
        await using var db = CreateRecordedBackendConfigurationDbContext();
        var actors = Substitute.For<IAdhocActorResolver>();
        actors.ResolveWebAsync().Returns(AdhocTestKit.Owner());
        var rest = new AdhocController(AdhocTestKit.CreateSut(db), actors,
            Substitute.For<IBackendConfigurationLocalizationService>(), new AdhocAdminService(db),
            new AdhocKpiService(db, new AdhocAccessResolver(db)));

        await rest.ListAreas(property);
        await rest.CreateAreas(new AdhocAreaCreateModel { PropertyId = property, Names = ["Stald 1", "Kontor"] });
        db.ChangeTracker.Clear();
        var areas = await db.AdhocAreas.AsNoTracking().Where(x => x.PropertyId == property).ToListAsync();
        Assert.That(areas, Has.Count.EqualTo(2));
        await rest.RenameArea(areas.Single(x => x.Name == "Kontor").Id, new AdhocAreaRenameModel { Name = "Kontor 2" });
        await rest.DeleteArea(areas.Single(x => x.Name == "Stald 1").Id);
    }

    /// <summary>A slurry tank on area 3 ("03. Flydelag"): the area rules service creates, renames and deletes it.</summary>
    private async Task SlurryTankAsync()
    {
        var core = await SdkAsync();
        var languages = await MicrotingDbContext!.Languages.AsNoTracking()
            .Where(x => x.LanguageCode == "da" || x.LanguageCode == "en-US")
            .ToListAsync();
        var danish = languages.Single(x => x.LanguageCode == "da");
        var property = await SeedPropertyAsync("Gyllegården");

        var bc = BackendConfigurationPnDbContext!;
        if (!await bc.Areas.AnyAsync(x => x.Id == 3))
        {
            await new Area { Id = 3, Type = AreaTypesEnum.Type2, CreatedByUserId = 1, UpdatedByUserId = 1 }.Create(bc);
        }

        var propertyFolder = await bc.Properties.Where(x => x.Id == property).Select(x => x.FolderId).SingleAsync();
        var areaFolder = await core.FolderCreate(languages
            .Select(x => new Microting.eForm.Infrastructure.Models.CommonTranslationsModel
                { LanguageId = x.Id, Name = "03. Flydelag", Description = "" })
            .ToList(), propertyFolder);
        var areaProperty = new AreaProperty
        {
            PropertyId = property, AreaId = 3, Checked = true, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await areaProperty.Create(bc);
        await new ProperyAreaFolder
        {
            ProperyAreaAsignmentId = areaProperty.Id, FolderId = areaFolder, CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(bc);

        var user = Substitute.For<IUserService>();
        user.UserId.Returns(1);
        user.GetCurrentUserLanguage().Returns(Task.FromResult(danish));
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(core));

        await using var db = CreateRecordedBackendConfigurationDbContext();
        await using var itemsPlanning = CreateFreshItemsPlanningDbContext();
        var rules = new BackendConfigurationAreaRulesService(coreHelper, user, db,
            Substitute.For<IBackendConfigurationLocalizationService>(), itemsPlanning);

        var created = await rules.Create(new AreaRulesCreateModel
        {
            PropertyAreaId = areaProperty.Id,
            AreaRules =
            [
                new()
                {
                    TranslatedNames = languages
                        .Select(x => new CommonDictionaryModel { Id = x.Id, Name = "Gylletank 1", Description = "" })
                        .ToList(),
                    TypeSpecificFields = new TypeSpecificFields
                    {
                        Type = AreaRuleT2TypesEnum.Open, Alarm = AreaRuleT2AlarmsEnum.No, DayOfWeek = 1, EformId = 0
                    }
                }
            ]
        });
        Assert.That(created.Success, Is.True, created.Message);
        db.ChangeTracker.Clear();
        var ruleId = await db.AreaRules.AsNoTracking().Where(x => x.PropertyId == property && x.AreaId == 3)
            .Select(x => x.Id).SingleAsync();
        db.ChangeTracker.Clear();

        var renamed = await rules.Update(new AreaRuleUpdateModel
        {
            Id = ruleId,
            TranslatedNames = languages
                .Select(x => new CommonTranslationsModel
                    { Id = x.Id, LanguageId = x.Id, Name = "Gylletank Nord", Description = "" })
                .ToList(),
            TypeSpecificFields = new TypeSpecificFields
            {
                Type = AreaRuleT2TypesEnum.Open, Alarm = AreaRuleT2AlarmsEnum.No, DayOfWeek = 0, RepeatEvery = 1
            }
        });
        Assert.That(renamed.Success, Is.True, renamed.Message);
        db.ChangeTracker.Clear();
        var deleted = await rules.Delete(ruleId);
        Assert.That(deleted.Success, Is.True, deleted.Message);
    }

    /// <summary>
    /// The legacy "05. Halebid" seed (<see cref="SharedAreasTestBase.SeedLegacyHalebidAsync"/>) with the fixture's
    /// plugin context swapped for a recorded one while it runs.
    /// </summary>
    private async Task LegacyHalebidSeedAsync()
    {
        var original = BackendConfigurationPnDbContext;
        var recorded = CreateRecordedBackendConfigurationDbContext();
        BackendConfigurationPnDbContext = recorded;
        try
        {
            await SeedLegacyHalebidAsync();
        }
        finally
        {
            BackendConfigurationPnDbContext = original;
            await recorded.DisposeAsync();
        }
    }
}
