#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceProperties;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceProperties;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceProperties;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>What the "Compliance (ny)" › "Ejendomme" (R7) fixtures share: the service, unique data and read-backs.</summary>
public abstract class CompliancePropertiesTestBase : LederWorkerTestBase
{
    protected const string Removed = Constants.WorkflowStates.Removed;
    protected const int NoLimit = 100000;

    protected CompliancePropertiesService Sut(int maxChr = NoLimit, int maxCvr = NoLimit, ICvrLookup? lookup = null)
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        var settings = Substitute.For<IPluginDbOptions<BackendConfigurationBaseSettings>>();
        settings.Value.Returns(new BackendConfigurationBaseSettings { MaxChrNumbers = maxChr, MaxCvrNumbers = maxCvr });
        return new CompliancePropertiesService(BackendConfigurationPnDbContext!, ItemsPlanningPnDbContext!,
            LederTestData.CoreHelper(Core), ServiceCaller(ActorId, isAdmin: true), settings, localization,
            lookup ?? Substitute.For<ICvrLookup>());
    }

    protected static string Unique(int digits) =>
        string.Concat(Enumerable.Range(0, digits).Select(_ => (char)('0' + Random.Shared.Next(10))));

    protected static PropertySaveModel Model(string? chr = null, string? cvr = null, string? name = null,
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

    protected static PropertySaveModel WithAddressName(PropertySaveModel model)
    {
        model.Name = CompliancePropertiesService.AddressLine(model.Street!, model.ZipCode!, model.City!);
        return model;
    }

    protected async Task<Property> StoredAsync(int id)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.Properties.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    protected async Task<string> TagNameAsync(Property property) =>
        (await ItemsPlanningPnDbContext!.PlanningTags.AsNoTracking().SingleAsync(x => x.Id == property.ItemPlanningTagId))
        .Name;

    /// <summary>The refusal's keys, comma separated.</summary>
    protected static async Task<string> RefusalAsync(Func<Task> call) =>
        string.Join(",", (await Assert.ThrowsAsync<ComplianceRequestException>(call)).ErrorKeys);
}
