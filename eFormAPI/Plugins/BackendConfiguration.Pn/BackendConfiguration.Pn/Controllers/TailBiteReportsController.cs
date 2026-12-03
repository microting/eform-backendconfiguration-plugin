/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/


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
