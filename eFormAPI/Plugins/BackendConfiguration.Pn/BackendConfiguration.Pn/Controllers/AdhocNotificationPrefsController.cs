// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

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
