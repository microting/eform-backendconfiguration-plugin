// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.TailBite;
using static TailBiteRunner;

/// <summary>The tail-bite Overblik page of a property. The manager check is the service's.</summary>
[Authorize]
[Route("api/backend-configuration-pn/tail-bite")]
public class TailBiteOverviewController(ITailBiteAccess access, ITailBiteOverviewService overview) : Controller
{
    // from / to: Copenhagen calendar dates (yyyy-MM-dd), both optional, snapped to whole ISO weeks.
    [HttpGet("properties/{propertyId:int}/overview")]
    public Task<OperationDataResult<TailBiteOverview>> Overview(int propertyId, [FromQuery] string? from = null, [FromQuery] string? to = null)
        => Run(access, site => overview.OverviewAsync(site, propertyId, from, to));
}
