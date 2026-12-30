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
using Services.TailBite;
using static TailBiteRunner;

/// <summary>
/// Tail-bite (halebid) outbreak handling for the web: list, detail, risk assessment, follow-up actions, close and
/// registration cancel. The manager check is the service's.
/// </summary>
[Authorize]
[Route("api/backend-configuration-pn/tail-bite")]
public class TailBiteOutbreaksController(ITailBiteAccess access, ITailBiteOutbreakService outbreaks) : Controller
{
    [HttpGet("properties/{propertyId:int}/outbreaks")]
    public Task<OperationDataResult<IReadOnlyList<OutbreakSummary>>> List(int propertyId, [FromQuery] bool openOnly = true)
        => Run(access, site => outbreaks.ListAsync(site, propertyId, openOnly));

    [HttpGet("properties/{propertyId:int}/outbreaks/open-count")]
    public Task<OperationDataResult<OpenOutbreakCount>> OpenCount(int propertyId)
        => Run(access, site => outbreaks.OpenCountAsync(site, propertyId));

    [HttpGet("outbreaks/{id:int}")]
    public Task<OperationDataResult<OutbreakDetail>> Get(int id) => Run(access, site => outbreaks.GetAsync(site, id));

    [HttpPut("outbreaks/{id:int}/assessment")]
    public Task<OperationResult> SaveAssessment(int id, [FromBody] SaveAssessmentRequest request)
        => WithBody(request, r =>
        {
            if (r.Answers is not { } answers)
                return Task.FromResult(new OperationResult(false, "answers is required"));
            var newActions = new List<ActionInput>();
            foreach (var action in r.NewActions ?? [])
            {
                if (action?.Factor is not { } factor || !Enum.IsDefined(factor))
                    return Task.FromResult(new OperationResult(false, "factor is required and must be a known factor"));
                newActions.Add(new ActionInput(factor, action.Description, action.ResponsibleSiteId, action.FollowUpDate));
            }

            return Run(access, site => outbreaks.SaveAssessmentAsync(site, id, answers, newActions));
        });

    [HttpPut("actions/{id:int}/done")]
    public Task<OperationResult> SetActionDone(int id, [FromBody] ActionDoneRequest request)
        => WithBody(request, r =>
            r.Done is { } done
            ? Run(access, site => outbreaks.SetActionDoneAsync(site, id, done))
            : Task.FromResult(new OperationResult(false, "done is required")));

    [HttpPut("actions/{id:int}/withdraw")]
    public Task<OperationResult> WithdrawAction(int id, [FromBody] ReasonRequest request)
        => WithBody(request, r =>
            Run(access, site => outbreaks.WithdrawActionAsync(site, id, r.Reason)));

    [HttpPut("actions/{id:int}/reassign")]
    public Task<OperationResult> ReassignAction(int id, [FromBody] ReassignRequest request)
        => WithBody(request, r =>
            Run(access, site => outbreaks.ReassignActionAsync(site, id, r.ResponsibleSiteId)));

    [HttpPut("outbreaks/{id:int}/close")]
    public Task<OperationResult> Close(int id) => Run(access, site => outbreaks.CloseAsync(site, id));

    [HttpPut("registrations/{id:int}/cancel")]
    public Task<OperationResult> CancelRegistration(int id, [FromBody] ReasonRequest request)
        => WithBody(request, r =>
            Run(access, site => outbreaks.CancelRegistrationAsync(site, id, r.Reason)));
}
