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

/// <summary>The tail-bite Reports tab: one GET per report card, each for a tail-bite manager of the property (checked by the service).</summary>
[Authorize]
[Route("api/backend-configuration-pn/tail-bite")]
public class TailBiteReportsController(ITailBiteAccess access, ITailBiteReportsService reports) : Controller
{
    [HttpGet("properties/{propertyId:int}/reports/factors")]
    public Task<OperationDataResult<TailBiteFactorReport>> Factors(int propertyId, [FromQuery] int months = 12)
        => Run(access, site => reports.FactorsAsync(site, propertyId, months));

    [HttpGet("properties/{propertyId:int}/reports/action-effect")]
    public Task<OperationDataResult<TailBiteActionEffectReport>> ActionEffect(int propertyId, [FromQuery] int months = 12)
        => Run(access, site => reports.ActionEffectAsync(site, propertyId, months));

    /// <summary>"Compare properties": every property the caller manages, not one property, so the route has no property id.</summary>
    [HttpGet("reports/compare")]
    public Task<OperationDataResult<TailBiteCompareReport>> Compare([FromQuery] int weeks = 12)
        => Run(access, site => reports.CompareAsync(site, weeks));
}
