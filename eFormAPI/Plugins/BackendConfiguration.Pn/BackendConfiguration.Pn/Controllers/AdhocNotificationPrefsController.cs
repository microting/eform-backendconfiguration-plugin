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

using Sentry;

#nullable enable

namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Infrastructure.Models.Adhoc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Services.BackendConfigurationAdhocService.Notifications;

/// <summary>
/// The calling web user's own e-mail preference for tasks submitted to Til fordeling (phase 4; the UI is WS-U's).
/// Any logged-in plugin user may read and write their own, so the Adhoc role filter is not applied.
/// </summary>
[Authorize(Policy = BackendConfigurationClaims.AccessBackendConfigurationPlugin)]
[Route("api/backend-configuration-pn/adhoc/notification-prefs")]
public class AdhocNotificationPrefsController(IAdhocUserPrefsService prefs) : Controller
{
    [HttpGet]
    public async Task<OperationDataResult<AdhocEmailPrefsModel>> Get() =>
        new(true, AdhocEmailPrefsModel.From(await prefs.GetEmailModeAsync()));

    [HttpPut]
    public async Task<IActionResult> Put([FromBody] AdhocEmailPrefsModel model)
    {
        if (AdhocEmailPrefsModel.Parse(model?.EmailMode) is not { } mode)
        {
            return BadRequest(new OperationResult(false, "emailMode must be none, perEvent or dailySummary."));
        }

        await prefs.SetEmailModeAsync(mode);
        return Ok(new OperationDataResult<AdhocEmailPrefsModel>(true, AdhocEmailPrefsModel.From(mode)));
    }
}
