#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceProperties;

using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceProperties;
using BackendConfiguration.Pn.Infrastructure.Models.Properties;
using BackendConfiguration.Pn.Services.ComplianceProperties;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;

/// <summary>
/// "Compliance (ny)" › "Ejendomme" (R7) against the real databases: the new create and update write the structured
/// address, Ejer and Source through the shared helpers, the rules of <see cref="PropertyValidator"/>, and the
/// two fixes on the shared helpers (atomic create, Update makes a missing folder). Fictional data only;
/// every street, CHR and CVR is unique per test. The overview's tests are in
/// CompliancePropertiesOverviewTests, in namespace ControlSets because they read PropertyLocations (NewTableGuard).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class CompliancePropertiesServiceTests : CompliancePropertiesTestBase
{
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
        var id = (await Sut().CreateAsync(WithAddressName(Model(chr: Unique(6), cvr: Unique(8))))).Model!.Id;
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
