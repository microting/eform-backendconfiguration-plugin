// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Controllers;

using System;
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
/// Read endpoints the tail-bite web admin needs beyond the setup and outbreak controllers: the property list with
/// the enabled flag and a property's workers (the managers dialog), the caller's own enabled properties (the area's
/// picker), the workers a manager can make responsible (the outbreak page), and rules, rule history, current pig counts
/// and an outbreak's registration rows (caller-checked by the service).
/// The managers dialog's two lists are management routes like enable and the manager toggle: they expose every property
/// and the PropertyWorker ids the toggle takes, so they need plugin access plus the worker-update permission
/// (DeviceUsers.Update, as for editing a property worker). The outbreak page must not use them: a tail-bite manager need
/// not hold that permission, so it has its own manager-checked list with names only.
/// </summary>
[Authorize]
[Route("api/backend-configuration-pn/tail-bite")]
public class TailBiteWebController(ITailBiteAccess access, ITailBiteWebQueryService queries) : Controller
{
    [HttpGet("properties")]
    [Authorize(Policy = BackendConfigurationClaims.AccessBackendConfigurationPlugin)]
    [Authorize(Policy = AuthConsts.EformPolicies.DeviceUsers.Update)]
    public Task<OperationDataResult<IReadOnlyList<TailBitePropertyStatus>>> ListProperties()
        => Run(() => queries.ListPropertiesAsync());

    // Caller-scoped, for the tail-bite area's property picker: only the enabled properties the caller works on.
    [HttpGet("my-properties")]
    public Task<OperationDataResult<IReadOnlyList<TailBitePropertyStatus>>> MyProperties()
        => Run(access, site => queries.ListCallerPropertiesAsync(site));

    [HttpGet("properties/{propertyId:int}/workers")]
    [Authorize(Policy = BackendConfigurationClaims.AccessBackendConfigurationPlugin)]
    [Authorize(Policy = AuthConsts.EformPolicies.DeviceUsers.Update)]
    public Task<OperationDataResult<IReadOnlyList<TailBiteWorker>>> ListWorkers(int propertyId)
        => Run(() => queries.ListWorkersAsync(propertyId));

    // Caller-checked (a tail-bite manager of the property), for the outbreak page's responsible-person pickers.
    [HttpGet("properties/{propertyId:int}/assignable-workers")]
    public Task<OperationDataResult<IReadOnlyList<TailBiteAssignableWorker>>> AssignableWorkers(int propertyId)
        => Run(access, site => queries.ListAssignableWorkersAsync(site, propertyId));

    [HttpGet("properties/{propertyId:int}/rules")]
    public Task<OperationDataResult<IReadOnlyList<RuleDto>>> ListRules(int propertyId)
        => Run(access, site => queries.ListRulesAsync(site, propertyId));

    [HttpGet("rules/{id:int}/history")]
    public Task<OperationDataResult<IReadOnlyList<RuleVersionDto>>> RuleHistory(int id)
        => Run(access, site => queries.RuleHistoryAsync(site, id));

    [HttpGet("properties/{propertyId:int}/occupancy")]
    public Task<OperationDataResult<IReadOnlyList<OccupancyDto>>> CurrentOccupancy(int propertyId)
        => Run(access, site => queries.CurrentOccupancyAsync(site, propertyId));

    [HttpGet("outbreaks/{id:int}/registrations")]
    public Task<OperationDataResult<OutbreakRegistrations>> OutbreakRegistrations(int id)
        => Run(access, site => queries.OutbreakRegistrationsAsync(site, id));

    // Manager-checked: the registrations tab. from/to are Copenhagen calendar days (yyyy-MM-dd), both included.
    [HttpGet("properties/{propertyId:int}/registrations")]
    public Task<OperationDataResult<RegistrationList>> Registrations(int propertyId, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int? locationId, [FromQuery] int? siteId, [FromQuery] bool includeCancelled = false, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
        => Run(access, site => queries.RegistrationsAsync(site, propertyId,
            new RegistrationListQuery(from, to, locationId, siteId, includeCancelled, page, pageSize)));
}
