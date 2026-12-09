#nullable enable
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Controllers;

/// <summary>
/// Minimum Compliance app version per platform for this customer. Any signed-in user may read it
/// (CanEdit says whether they may change it); only the tenant's first user writes.
/// </summary>
[Authorize]
[Route("api/backend-configuration-pn/app-version-policy")]
public partial class AppVersionPolicyController(
    IPluginDbOptions<BackendConfigurationBaseSettings> options,
    IUserService userService,
    BackendConfigurationPnDbContext dbContext) : Controller
{
    [GeneratedRegex(@"^[0-9]+(\.[0-9]+){0,2}$")]
    private static partial Regex VersionPattern();

    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<OperationDataResult<AppVersionPolicyModel>> Get()
    {
        var userId = userService.UserId;
        // 0 = not signed in; an empty users table also yields 0, which must never read as "first user".
        var canEdit = userId >= 1 && userId == await userService.GetFirstUserIdInDb();
        return new OperationDataResult<AppVersionPolicyModel>(true, new AppVersionPolicyModel
        {
            MinAppVersionAndroid = options.Value.MinAppVersionAndroid ?? "",
            MinAppVersionIos = options.Value.MinAppVersionIos ?? "",
            CanEdit = canEdit
        });
    }

    [HttpPut]
    [FirstUserOnly]
    public async Task<OperationResult> Put([FromBody] AppVersionPolicyModel? model)
    {
        if (model is null)
        {
            return new OperationResult(false, "Request body is required");
        }

        var android = Normalize(model.MinAppVersionAndroid);
        var ios = Normalize(model.MinAppVersionIos);
        if (!IsValid(android) || !IsValid(ios))
        {
            return new OperationResult(false, "Minimum app version must be major.minor.patch (digits only) or empty");
        }

        await options.UpdateDb(s =>
        {
            s.MinAppVersionAndroid = android;
            s.MinAppVersionIos = ios;
        }, dbContext, userService.UserId);
        return new OperationResult(true);
    }

    private static string Normalize(string? v) => (v ?? "").Trim();

    private static bool IsValid(string v) => v.Length == 0 || VersionPattern().IsMatch(v);
}
