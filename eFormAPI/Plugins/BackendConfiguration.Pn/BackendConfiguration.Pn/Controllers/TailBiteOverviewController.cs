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
