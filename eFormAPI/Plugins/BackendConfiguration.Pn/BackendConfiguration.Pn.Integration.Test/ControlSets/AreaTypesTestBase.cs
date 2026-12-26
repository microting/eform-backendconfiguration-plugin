#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.SharedAreas;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using NSubstitute;

/// <summary>
/// The area-type fixtures: part 6's tenant (<see cref="SharedAreasTestBase"/>), whose clean-up does not know the area
/// type tables, so every test starts without types and without a type on any area. DELETE, not TRUNCATE, because of
/// the foreign keys.
/// </summary>
public abstract class AreaTypesTestBase : SharedAreasTestBase
{
    [SetUp]
    public async Task ForgetAreaTypes()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.Database.ExecuteSqlRawAsync("UPDATE `PropertyLocations` SET `AreaTypeId` = NULL");
        await db.Database.ExecuteSqlRawAsync("DELETE FROM `AreaTypeModuleVersions`");
        await db.Database.ExecuteSqlRawAsync("DELETE FROM `AreaTypeModules`");
        await db.Database.ExecuteSqlRawAsync("DELETE FROM `AreaTypeVersions`");
        await db.Database.ExecuteSqlRawAsync("DELETE FROM `AreaTypes`");
    }

    /// <summary>
    /// The service over <paramref name="db"/>, as user <paramref name="userId"/>. The localization returns the key,
    /// with any <c>{0}</c> replaced by the argument.
    /// </summary>
    protected static AreaTypeService NewAreaTypeService(BackendConfigurationPnDbContext db, int userId = 42)
    {
        var user = Substitute.For<IUserService>();
        user.UserId.Returns(userId);
        return new AreaTypeService(db, user, KeyLocalization());
    }

    /// <summary>A localization that answers with the key itself, any <c>{0}</c> replaced by the argument.</summary>
    protected static IBackendConfigurationLocalizationService KeyLocalization()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(x => x.ArgAt<string>(0));
        localization.GetString(Arg.Any<string>(), Arg.Any<object[]>())
            .Returns(x => string.Format(x.ArgAt<string>(0), x.ArgAt<object[]>(1)));
        return localization;
    }
}
