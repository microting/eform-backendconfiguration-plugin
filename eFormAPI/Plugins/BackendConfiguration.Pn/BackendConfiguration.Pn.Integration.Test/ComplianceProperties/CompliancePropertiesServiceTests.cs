#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceProperties;

using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceProperties;
using BackendConfiguration.Pn.Infrastructure.Models.Properties;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceProperties;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// "Compliance (ny)" › "Ejendomme" (R7) against the real databases: the new create and update write the structured
/// address, Ejer and Source through the shared helpers, the rules of <see cref="PropertyValidator"/>, the overview's
/// counts, and the two fixes on the shared helpers (atomic create, Update makes a missing folder). Fictional data only;
/// every street, CHR and CVR is unique per test.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class CompliancePropertiesServiceTests : LederWorkerTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const int NoLimit = 100000;

    private CompliancePropertiesService Sut(int maxChr = NoLimit, int maxCvr = NoLimit, ICvrLookup? lookup = null)
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        var settings = Substitute.For<IPluginDbOptions<BackendConfigurationBaseSettings>>();
        settings.Value.Returns(new BackendConfigurationBaseSettings { MaxChrNumbers = maxChr, MaxCvrNumbers = maxCvr });
        return new CompliancePropertiesService(BackendConfigurationPnDbContext!, ItemsPlanningPnDbContext!,
            LederTestData.CoreHelper(Core), ServiceCaller(ActorId, isAdmin: true), settings, localization,
            lookup ?? Substitute.For<ICvrLookup>());
    }

    private static string Unique(int digits) =>
        string.Concat(Enumerable.Range(0, digits).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static PropertySaveModel Model(string? chr = null, string? cvr = null, string? name = null,
        string? street = null) => new()
    {
        Street = street ?? $"Testvej {Guid.NewGuid():N}",
        ZipCode = "6600",
        City = "Vejen",
        Name = name,
        Chr = chr,
        Cvr = cvr,
        OwnerName = " Hedegård ApS ",
        LanguageIds = []
    };

    private static PropertySaveModel WithAddressName(PropertySaveModel model)
    {
        model.Name = CompliancePropertiesService.AddressLine(model.Street!, model.ZipCode!, model.City!);
        return model;
    }

    private async Task<Property> StoredAsync(int id)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.Properties.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    private async Task<string> TagNameAsync(Property property) =>
        (await ItemsPlanningPnDbContext!.PlanningTags.AsNoTracking().SingleAsync(x => x.Id == property.ItemPlanningTagId))
        .Name;

    /// <summary>The refusal's keys, comma separated.</summary>
    private static async Task<string> RefusalAsync(Func<Task> call) =>
        string.Join(",", (await Assert.ThrowsAsync<ComplianceRequestException>(call)).ErrorKeys);

    [Test]
    public async Task Create_WritesTheStructuredAddressOwnerAndSource_AndNamesTheTagOnce()
    {
        var model = WithAddressName(Model(chr: Unique(6), cvr: Unique(8)));

        var result = await Sut().CreateAsync(model);

        Assert.That(result.Success, Is.True, result.Message);
        var stored = await StoredAsync(result.Model!.Id);
        var line = $"{model.Street}, 6600 Vejen";
        var tagName = await TagNameAsync(stored);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Street, Is.EqualTo(model.Street));
            Assert.That(stored.ZipCode, Is.EqualTo("6600"));
            Assert.That(stored.City, Is.EqualTo("Vejen"));
            Assert.That(stored.Address, Is.EqualTo(line), "the legacy Address mirrors the structured fields");
            Assert.That(stored.Name, Is.EqualTo(line));
            Assert.That(stored.OwnerName, Is.EqualTo("Hedegård ApS"));
            Assert.That(stored.Source, Is.EqualTo(CompliancePropertiesService.ManualSource));
            Assert.That(stored.FolderId, Is.Not.Null);
            Assert.That(stored.EntitySelectListAreas, Is.Not.Null);
            Assert.That(tagName, Is.EqualTo($"0. {line}"), "EJ-4: no doubled address");
        });
    }

    [Test]
    public async Task Create_WithAnOwnName_KeepsTheOldTagName()
    {
        var model = Model(name: $"Hedegård {Guid.NewGuid():N}");

        var result = await Sut().CreateAsync(model);

        var stored = await StoredAsync(result.Model!.Id);
        Assert.That(await TagNameAsync(stored), Is.EqualTo($"0. {model.Name} - {stored.Address}"));
    }

    [Test]
    public async Task Create_EmptyNumbersAreNull_AndTwoAddressOnlyPropertiesAreAllowed_AndUseNoLicence()
    {
        var first = await Sut(maxChr: 0, maxCvr: 0).CreateAsync(WithAddressName(Model(chr: " ", cvr: "")));
        var second = await Sut(maxChr: 0, maxCvr: 0).CreateAsync(WithAddressName(Model()));

        Assert.That(first.Success && second.Success, Is.True);
        var stored = await StoredAsync(first.Model!.Id);
        Assert.That(stored.CHR, Is.Null);
        Assert.That(stored.CVR, Is.Null);
    }

    [Test]
    public async Task Create_TheSamePairOnAnotherLiveProperty_IsRefused_ButOneSharedNumberIsNot()
    {
        var chr = Unique(6);
        var cvr = Unique(8);
        await Sut().CreateAsync(WithAddressName(Model(chr: chr, cvr: cvr)));

        Assert.That(await RefusalAsync(() => Sut().CreateAsync(WithAddressName(Model(chr: chr, cvr: cvr)))),
            Is.EqualTo(PropertyValidator.AlreadyExists));
        // Two sites under one CVR without a CHR, or with another CHR: allowed.
        Assert.That((await Sut().CreateAsync(WithAddressName(Model(cvr: cvr)))).Success, Is.True);
        Assert.That((await Sut().CreateAsync(WithAddressName(Model(chr: Unique(6), cvr: cvr)))).Success, Is.True);
    }

    [Test]
    public async Task Create_TheLicenceLimitCountsDistinctNumbers()
    {
        var cvr = Unique(8);
        await Sut().CreateAsync(WithAddressName(Model(cvr: cvr)));
        await Sut().CreateAsync(WithAddressName(Model(cvr: cvr)));
        var inUse = await BackendConfigurationPnDbContext!.Properties
            .Where(x => x.WorkflowState != Removed && x.CVR != null && x.CVR != "").Select(x => x.CVR).Distinct()
            .CountAsync();

        // At the limit: a number in use is still allowed, a new one is not.
        Assert.That((await Sut(maxCvr: inUse).CreateAsync(WithAddressName(Model(cvr: cvr)))).Success, Is.True);
        Assert.That(await RefusalAsync(() => Sut(maxCvr: inUse).CreateAsync(WithAddressName(Model(cvr: Unique(8))))),
            Is.EqualTo(PropertyValidator.MaxCvrNumbersReached));
        Assert.That((await Sut(maxCvr: inUse + 1).CreateAsync(WithAddressName(Model(cvr: Unique(8))))).Success,
            Is.True);
    }

    [Test]
    public async Task Create_RefusesMissingAddressFieldsAndName_BeforeWritingAnything()
    {
        var before = await BackendConfigurationPnDbContext!.Properties.CountAsync();
        var model = new PropertySaveModel { Street = " ", ZipCode = "66", City = "", Name = "x" };

        Assert.That(await RefusalAsync(() => Sut().CreateAsync(model)), Is.EqualTo(string.Join(",",
            CompliancePropertyErrors.StreetRequired, CompliancePropertyErrors.ZipCodeInvalid,
            CompliancePropertyErrors.CityRequired)));
        Assert.That(await RefusalAsync(() => Sut().CreateAsync(Model(name: " "))),
            Is.EqualTo(PropertyValidator.NameRequired));
        Assert.That(await BackendConfigurationPnDbContext.Properties.CountAsync(), Is.EqualTo(before));
    }

    [Test]
    public async Task Update_WritesTheNewFields_KeepsLanguagesAndWorkOrders_AndRenamesTheTag()
    {
        var created = await Sut().CreateAsync(WithAddressName(Model(cvr: Unique(8))));
        var id = created.Model!.Id;
        var language = await MicrotingDbContext!.Languages.FirstAsync();
        await new PropertySelectedLanguage
        {
            PropertyId = id, LanguageId = language.Id, CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        }.Create(BackendConfigurationPnDbContext!);
        var model = WithAddressName(Model(cvr: Unique(8), street: $"Nyvej {Guid.NewGuid():N}"));
        model.OwnerName = null;

        var result = await Sut().UpdateAsync(id, model);

        Assert.That(result.Success, Is.True, result.Message);
        var stored = await StoredAsync(id);
        var tagName = await TagNameAsync(stored);
        var languages = await BackendConfigurationPnDbContext!.PropertySelectedLanguages.AsNoTracking()
            .CountAsync(x => x.PropertyId == id && x.WorkflowState != Removed);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Street, Is.EqualTo(model.Street));
            Assert.That(stored.Address, Is.EqualTo(model.Name));
            Assert.That(stored.CVR, Is.EqualTo(model.Cvr));
            Assert.That(stored.OwnerName, Is.Null);
            Assert.That(stored.Source, Is.EqualTo(CompliancePropertiesService.ManualSource));
            Assert.That(stored.WorkorderEnable, Is.False);
            Assert.That(tagName, Is.EqualTo($"0. {model.Name}"));
            Assert.That(languages, Is.EqualTo(1), "the dialog does not show languages, so they stay");
        });
    }

    [Test]
    public async Task Update_ARowThatAlreadySharesItsPair_KeepsSaving_ButMovingOntoATakenPairIsRefused()
    {
        var chr = Unique(6);
        var cvr = Unique(8);
        await Sut().CreateAsync(WithAddressName(Model(chr: chr, cvr: cvr)));
        var b = (await Sut().CreateAsync(WithAddressName(Model(chr: Unique(6), cvr: cvr)))).Model!.Id;
        // A shared pair as the old Update allowed it.
        var stored = await BackendConfigurationPnDbContext!.Properties.SingleAsync(x => x.Id == b);
        stored.CHR = chr;
        await stored.Update(BackendConfigurationPnDbContext);

        Assert.That((await Sut().UpdateAsync(b, WithAddressName(Model(chr: chr, cvr: cvr)))).Success, Is.True);
        var c = (await Sut().CreateAsync(WithAddressName(Model(chr: Unique(6), cvr: cvr)))).Model!.Id;
        Assert.That(await RefusalAsync(() => Sut().UpdateAsync(c, WithAddressName(Model(chr: chr, cvr: cvr)))),
            Is.EqualTo(PropertyValidator.AlreadyExists));
    }

    [Test]
    public async Task Update_OfOneOfTwoAddressOnlyPropertiesWithTheSameAddress_Saves()
    {
        var model = WithAddressName(Model());
        var first = (await Sut().CreateAsync(model)).Model!.Id;
        await Sut().CreateAsync(WithAddressName(Model(street: model.Street)));
        model.OwnerName = "Ny ejer";

        var result = await Sut().UpdateAsync(first, model);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That((await StoredAsync(first)).OwnerName, Is.EqualTo("Ny ejer"));
    }

    [Test]
    public async Task Update_OfARemovedProperty_IsNotFound()
    {
        var id = (await Sut().CreateAsync(WithAddressName(Model()))).Model!.Id;
        var stored = await BackendConfigurationPnDbContext!.Properties.SingleAsync(x => x.Id == id);
        await stored.Delete(BackendConfigurationPnDbContext);

        var e = await Assert.ThrowsAsync<ComplianceRequestException>(() => Sut().UpdateAsync(id, WithAddressName(Model())));
        Assert.That(e.StatusCode, Is.EqualTo(404));
    }

    [Test]
    public async Task Index_CountsTheOpenTypedTopLevelAreas_WithTheirTypeColours()
    {
        var street = $"Arealvej {Guid.NewGuid():N}";
        var id = (await Sut().CreateAsync(WithAddressName(Model(street: street)))).Model!.Id;
        var db = BackendConfigurationPnDbContext!;
        async Task<int> TypeAsync(string colour, int sortOrder, bool closed = false)
        {
            var type = new AreaType
            {
                Name = $"Type {Guid.NewGuid():N}", NameKey = Guid.NewGuid().ToString("N"),
                Kind = PropertyLocationKind.Stable, Color = colour, SortOrder = sortOrder,
                ClosedAt = closed ? DateTime.UtcNow : null
            };
            await type.Create(db);
            return type.Id;
        }

        async Task<int> AreaAsync(int? typeId, int? parentId = null, PropertyLocationKind kind = PropertyLocationKind.Stable,
            bool closed = false, int sortOrder = 0)
        {
            var area = new PropertyLocation
            {
                PropertyId = id, ParentId = parentId, Kind = kind, Name = $"Område {Guid.NewGuid():N}",
                AreaTypeId = typeId, SortOrder = sortOrder, ClosedAt = closed ? DateTime.UtcNow : null
            };
            await area.Create(db);
            return area.Id;
        }

        var red = await TypeAsync("#ff0000", 2);
        var blue = await TypeAsync("#0000ff", 1);
        var closedType = await TypeAsync("#00ff00", 0, closed: true);
        var root = await AreaAsync(null, kind: PropertyLocationKind.PropertyRoot);
        var stable = await AreaAsync(red);                 // counts
        await AreaAsync(blue, parentId: root);             // counts: the root is no parent
        await AreaAsync(red, parentId: stable);            // nested: not counted
        await AreaAsync(null);                             // untyped: not counted
        await AreaAsync(red, closed: true);                // closed: not counted
        await AreaAsync(closedType);                       // a closed type: not a column in Opsætning
        var removed = await AreaAsync(blue);
        var removedArea = await db.PropertyLocations.SingleAsync(x => x.Id == removed);
        await removedArea.Delete(db);

        var result = await Sut().IndexAsync(new PropertyOverviewRequest { Search = street });

        var row = result.Model!.Items.Single();
        Assert.That(row.OpenTypedAreaCount, Is.EqualTo(2));
        Assert.That(row.TypeColours, Is.EqualTo(new[] { "#0000ff", "#ff0000" }), "ordered by the type's sort order");
    }

    [Test]
    public async Task Index_SearchesOwnerCvrAndName_FiltersByZip_AndListsEveryZip()
    {
        var owner = $"Ejer {Guid.NewGuid():N}";
        var model = WithAddressName(Model(cvr: Unique(8)));
        model.OwnerName = owner;
        model.ZipCode = "7400";
        model.City = "Herning";
        model = WithAddressName(model);
        var id = (await Sut().CreateAsync(model)).Model!.Id;

        var byOwner = await Sut().IndexAsync(new PropertyOverviewRequest { Search = owner.ToUpperInvariant() });
        var byCvr = await Sut().IndexAsync(new PropertyOverviewRequest { Search = model.Cvr });
        var byZip = await Sut().IndexAsync(new PropertyOverviewRequest { Zip = "7400" });
        var all = await Sut().IndexAsync(new PropertyOverviewRequest());

        Assert.Multiple(() =>
        {
            Assert.That(byOwner.Model!.Items.Select(x => x.Id), Is.EqualTo(new[] { id }));
            Assert.That(byCvr.Model!.Items.Select(x => x.Id), Does.Contain(id));
            Assert.That(byZip.Model!.Items.All(x => x.ZipCode == "7400"), Is.True);
            Assert.That(byZip.Model.ZipCodes.Select(x => x.Zip), Is.EqualTo(all.Model!.ZipCodes.Select(x => x.Zip)),
                "the postcode list does not shrink with the filter");
            Assert.That(all.Model.ZipCodes.Single(x => x.Zip == "7400").City, Is.EqualTo("Herning"));
            Assert.That(byOwner.Model.Total, Is.EqualTo(all.Model.Items.Count));
        });
    }

    [Test]
    public async Task CvrLookup_AnswersTheLookupsName_AndNullWhenItHasNone()
    {
        var lookup = Substitute.For<ICvrLookup>();
        lookup.OwnerNameAsync("12345678", Arg.Any<CancellationToken>()).Returns("Hedegård ApS");
        lookup.OwnerNameAsync("87654321", Arg.Any<CancellationToken>()).Returns((string?)null);

        Assert.That((await Sut(lookup: lookup).CvrLookupAsync(" 12345678 ")).Model!.OwnerName, Is.EqualTo("Hedegård ApS"));
        Assert.That((await Sut(lookup: lookup).CvrLookupAsync("87654321")).Model!.OwnerName, Is.Null);
    }

    [Test]
    public async Task OldCreate_ThatFailsInTheSdkSteps_LeavesNoLiveProperty_AndCanBeRetried()
    {
        var name = $"Halvfærdig {Guid.NewGuid():N}";
        var model = new PropertyCreateModel
        {
            Name = name, Address = "Testvej 1", Chr = Unique(6), Cvr = Unique(8), MainMailAddress = "", LanguagesIds = []
        };
        // The task folders need the German language: without it, the create fails after the property's own folder.
        var german = await MicrotingDbContext!.Languages.SingleAsync(x => x.LanguageCode == "de-DE");
        german.LanguageCode = "de-XX";
        await MicrotingDbContext.SaveChangesAsync();
        OperationDataResult<int> failed;
        try
        {
            failed = await BackendConfigurationPropertiesServiceHelper.Create(model, Core, ActorId,
                BackendConfigurationPnDbContext!, ItemsPlanningPnDbContext!, NoLimit, NoLimit);
        }
        finally
        {
            german.LanguageCode = "de-DE";
            await MicrotingDbContext.SaveChangesAsync();
        }

        Assert.That(failed.Success, Is.False);
        Assert.That(failed.Message, Is.EqualTo("ErrorWhileCreatingProperties"));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.Properties.AnyAsync(x => x.Name == name && x.WorkflowState != Removed), Is.False,
                "no live half-created property");
        }

        Assert.That(await ItemsPlanningPnDbContext!.PlanningTags.AsNoTracking()
            .AnyAsync(x => x.Name == $"0. {name} - Testvej 1" && x.WorkflowState != Removed), Is.False);

        var retry = await BackendConfigurationPropertiesServiceHelper.Create(model, Core, ActorId,
            BackendConfigurationPnDbContext!, ItemsPlanningPnDbContext!, NoLimit, NoLimit);
        Assert.That(retry.Success, Is.True, retry.Message);
        Assert.That((await StoredAsync(retry.Model)).FolderId, Is.Not.Null);
    }

    [Test]
    public async Task OldUpdate_MakesAMissingFolder_AndDropsStructuredFieldsThatNoLongerMatchTheAddress()
    {
        var id = (await Sut().CreateAsync(WithAddressName(Model()))).Model!.Id;
        var property = await BackendConfigurationPnDbContext!.Properties.SingleAsync(x => x.Id == id);
        property.FolderId = null;
        await property.Update(BackendConfigurationPnDbContext);
        var update = new PropertiesUpdateModel
        {
            Id = id, Name = property.Name, Address = property.Address, Chr = property.CHR, Cvr = property.CVR,
            LanguagesIds = [], MainMailAddress = ""
        };

        var same = await BackendConfigurationPropertiesServiceHelper.Update(update, Core,
            ServiceCaller(ActorId, isAdmin: true), BackendConfigurationPnDbContext, ItemsPlanningPnDbContext!, null);

        Assert.That(same.Success, Is.True, same.Message);
        var stored = await StoredAsync(id);
        Assert.That(stored.FolderId, Is.Not.Null, "the old half-created property is editable again");
        Assert.That(stored.Street, Is.Not.Null, "the address did not change: the structured fields stay");

        update.Address = "Et andet sted 2";
        var moved = await BackendConfigurationPropertiesServiceHelper.Update(update, Core,
            ServiceCaller(ActorId, isAdmin: true), BackendConfigurationPnDbContext, ItemsPlanningPnDbContext!, null);

        Assert.That(moved.Success, Is.True, moved.Message);
        stored = await StoredAsync(id);
        Assert.Multiple(() =>
        {
            Assert.That(stored.Address, Is.EqualTo("Et andet sted 2"));
            Assert.That(stored.Street, Is.Null);
            Assert.That(stored.ZipCode, Is.Null);
            Assert.That(stored.City, Is.Null);
        });
    }

    [Test]
    public async Task OldCreateAndUpdate_RefuseAnEmptyName()
    {
        var create = await BackendConfigurationPropertiesServiceHelper.Create(new PropertyCreateModel
            {
                Name = " ", Address = "Testvej 1", Chr = Unique(6), Cvr = Unique(8), MainMailAddress = "",
                LanguagesIds = []
            }, Core, ActorId, BackendConfigurationPnDbContext!, ItemsPlanningPnDbContext!, NoLimit, NoLimit);
        var update = await BackendConfigurationPropertiesServiceHelper.Update(new PropertiesUpdateModel
            {
                Id = (await Sut().CreateAsync(WithAddressName(Model()))).Model!.Id, Name = "", Address = "x",
                LanguagesIds = []
            }, Core, ServiceCaller(ActorId, isAdmin: true), BackendConfigurationPnDbContext!,
            ItemsPlanningPnDbContext!, null);

        Assert.That(create.Message, Is.EqualTo(PropertyValidator.NameRequired));
        Assert.That(update.Message, Is.EqualTo(PropertyValidator.NameRequired));
    }
}
