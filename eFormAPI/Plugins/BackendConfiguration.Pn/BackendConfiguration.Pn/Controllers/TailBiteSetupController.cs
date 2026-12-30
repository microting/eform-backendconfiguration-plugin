// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformAngularFrontendBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Services.TailBite;
using static TailBiteRunner;

/// <summary>
/// Tail-bite (halebid) setup for the web: location tree, occupancy, action types, rules and the manager toggle.
/// Authorization beyond being signed in is the service's; only the manager toggle is a management route
/// (plugin access plus DeviceUsers.Update, since a manager gains tail-bite manager rights).
/// </summary>
[Authorize]
[Route("api/backend-configuration-pn/tail-bite")]
public class TailBiteSetupController(ITailBiteAccess access, ITailBiteSetupService setup) : Controller
{
    // The rule dry run replays the last 90 days (the service default); the web page does not choose the window.
    private const int PreviewDays = 90;

    // TEMPORARY (#1425): first user only until the owner opens tail-bite manager setup to other admins.
    // Remove the [FirstUserOnly] here and the first-user check in TailBiteSetupControllerFirstUserGateTests then.
    [HttpPut("property-workers/{id:int}/manager")]
    [FirstUserOnly]
    [Authorize(Policy = BackendConfigurationClaims.AccessBackendConfigurationPlugin)]
    [Authorize(Policy = AuthConsts.EformPolicies.DeviceUsers.Update)]
    public Task<OperationResult> SetManager(int id, [FromBody] SetManagerRequest request)
        => WithBody(request, r =>
            r.IsManager is { } isManager
            ? Run(() => setup.SetManagerAsync(id, isManager))
            : Task.FromResult(new OperationResult(false, "isManager is required")));

    [HttpGet("properties/{propertyId:int}/tree")]
    public Task<OperationDataResult<LocationTree>> GetTree(int propertyId)
        => Run(access, site => setup.GetTreeAsync(site, propertyId));

    [HttpPost("locations")]
    public Task<OperationDataResult<int>> CreateLocation([FromBody] CreateLocationRequest request)
        => WithBodyData(request, r =>
            Run(access, site => setup.CreateLocationAsync(site, r.ParentId, r.Name)));

    [HttpPost("locations/range")]
    public Task<OperationDataResult<IReadOnlyList<int>>> CreatePenRange([FromBody] CreatePenRangeRequest request)
        => WithBodyData(request, r =>
            Run(access, site => setup.CreatePenRangeAsync(site, r.ParentId, r.Prefix, r.From, r.To)));

    [HttpPut("locations/{id:int}")]
    public Task<OperationResult> RenameLocation(int id, [FromBody] NameRequest request)
        => WithBody(request, r =>
            Run(access, site => setup.RenameLocationAsync(site, id, r.Name)));

    [HttpPut("locations/{id:int}/move")]
    public Task<OperationResult> MoveLocation(int id, [FromBody] MoveLocationRequest request)
        => WithBody(request, r =>
            Run(access, site => setup.MoveLocationAsync(site, id, r.NewParentId)));

    [HttpDelete("locations/{id:int}")]
    public Task<OperationResult> DeleteLocation(int id) => Run(access, site => setup.DeleteLocationAsync(site, id));

    [HttpPut("locations/{id:int}/occupancy")]
    public Task<OperationResult> SetOccupancy(int id, [FromBody] OccupancyRequest request)
        => WithBody(request, r =>
            Run(access, site => setup.SetOccupancyAsync(site, id, r.PigCount, r.ValidFromUtc)));

    [HttpGet("properties/{propertyId:int}/action-types")]
    public Task<OperationDataResult<IReadOnlyList<ActionTypeDto>>> ListActionTypes(int propertyId)
        => Run(access, site => setup.ListActionTypesAsync(site, propertyId));

    [HttpPost("properties/{propertyId:int}/action-types")]
    public Task<OperationDataResult<int>> CreateActionType(int propertyId, [FromBody] NameRequest request)
        => WithBodyData(request, r =>
            Run(access, site => setup.CreateActionTypeAsync(site, propertyId, r.Name)));

    [HttpPut("action-types/{id:int}")]
    public Task<OperationResult> RenameActionType(int id, [FromBody] NameRequest request)
        => WithBody(request, r =>
            Run(access, site => setup.RenameActionTypeAsync(site, id, r.Name)));

    [HttpDelete("action-types/{id:int}")]
    public Task<OperationResult> DeleteActionType(int id) => Run(access, site => setup.DeleteActionTypeAsync(site, id));

    [HttpPost("rules")]
    public Task<OperationDataResult<int>> CreateRule([FromBody] RuleInput input)
        => WithBodyData(input, r =>
            Run(access, site => setup.CreateRuleAsync(site, r)));

    [HttpPut("rules/{id:int}")]
    public Task<OperationResult> UpdateRule(int id, [FromBody] RuleInput input)
        => WithBody(input, r =>
            Run(access, site => setup.UpdateRuleAsync(site, id, r)));

    [HttpDelete("rules/{id:int}")]
    public Task<OperationResult> DeleteRule(int id) => Run(access, site => setup.DeleteRuleAsync(site, id));

    [HttpPost("rules/preview")]
    public Task<OperationDataResult<RulePreview>> PreviewRule([FromBody] RuleInput input)
        => WithBodyData(input, r =>
            Run(access, site => setup.PreviewRuleAsync(site, r, PreviewDays)));
}
