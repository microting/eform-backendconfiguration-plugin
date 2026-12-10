#nullable enable
using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Data.Seed.Data;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Delegates;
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

        // IPluginDbOptions.UpdateDb keys rows on the settings CLASS name and never inserts, so it cannot
        // reach this plugin's "BackendConfigurationSettings:*" rows. Upsert them directly.
        var prefix = BackendConfigurationSeedData.TagBackendConfigurationSettingsName;
        var userId = userService.UserId;
        await Upsert($"{prefix}:MinAppVersionAndroid", android, userId);
        await Upsert($"{prefix}:MinAppVersionIos", ios, userId);
        await dbContext.SaveChangesAsync();

        // Only after the save: rebind this pod's options from the DB.
        var reload = ReloadDbConfigurationDelegates.ReloadDbConfigurationDelegate;
        if (reload != null)
        {
            foreach (var func in reload.GetInvocationList())
            {
                func.DynamicInvoke();
            }
        }
        return new OperationResult(true);
    }

    private async Task Upsert(string name, string value, int userId)
    {
        var config = await dbContext.PluginConfigurationValues.FirstOrDefaultAsync(x => x.Name == name);
        if (config == null)
        {
            await dbContext.PluginConfigurationValues.AddAsync(new PluginConfigurationValue
            {
                Name = name,
                Value = value,
                Version = 1,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                WorkflowState = Constants.WorkflowStates.Created,
                CreatedByUserId = userId,
                UpdatedByUserId = userId
            });
            return;
        }

        if (config.Value == value)
        {
            return;
        }

        await dbContext.PluginConfigurationValueVersions.AddAsync(new PluginConfigurationValueVersion
        {
            Name = config.Name,
            Value = config.Value,
            Version = config.Version,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = userId,
            UpdatedByUserId = userId
        });
        config.Value = value;
        config.Version += 1;
        config.UpdatedAt = DateTime.UtcNow;
        config.UpdatedByUserId = userId;
    }

    private static string Normalize(string? v) => (v ?? "").Trim();

    private static bool IsValid(string v) => v.Length == 0 || (VersionPattern().IsMatch(v) && AllSegmentsFitInt(v));

    private static bool AllSegmentsFitInt(string v) => v.Split('.').All(seg => int.TryParse(seg, out _));
}
