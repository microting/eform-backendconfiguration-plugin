// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Controllers;

using Infrastructure.Models.Compliances.Index;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.Case.CaseEdit;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Services.BackendConfigurationCompliancesService;
using System.Threading.Tasks;

[Authorize]
[Route("api/backend-configuration-pn/compliances")]
public class CompliancesController : Controller
{
    private readonly IBackendConfigurationCompliancesService _backendConfigurationCompliancesService;

    public CompliancesController(IBackendConfigurationCompliancesService backendConfigurationCompliancesService)
    {
        _backendConfigurationCompliancesService = backendConfigurationCompliancesService;
    }

    [HttpGet]
    [Route("stats")]
    [AllowAnonymous]
    public Task<OperationDataResult<CompliancesStatsModel>> Stats()
    {
        return _backendConfigurationCompliancesService.Stats();
    }

    [HttpPost]
    [Route("index")]
    public Task<OperationDataResult<Paged<CompliancesModel>>> Index([FromBody] CompliancesRequestModel request)
    {
        return _backendConfigurationCompliancesService.Index(request);
    }

    [HttpGet]
    [Route("compliance")]
    public Task<OperationDataResult<int>> Compliance(int propertyId)
    {
        return _backendConfigurationCompliancesService.ComplianceStatus(propertyId);
    }

    [HttpDelete]
    [Route("delete/{id}")]
    [Authorize(Roles = EformRole.Admin)]
    public Task<OperationResult> Delete(int id)
    {
        return _backendConfigurationCompliancesService.Delete(id);
    }

    [HttpGet]
    // [Authorize(Policy = AuthConsts.EformPolicies.Cases.CaseRead)]
    [Route("cases")]
    public async Task<IActionResult> Read(int id, int templateId)
    {
        // if (! await _permissionsService.CheckEform(templateId,
        // AuthConsts.EformClaims.CasesClaims.CaseRead))
        // {
        // return Forbid();
        // }

        return Ok(await _backendConfigurationCompliancesService.Read(id).ConfigureAwait(false));
    }

    [HttpPut]
    [Route("cases")]
    // [Authorize(Policy = AuthConsts.EformPolicies.Cases.CaseUpdate)]
    public async Task<IActionResult> Update([FromBody] ReplyRequest model, [FromQuery] string source = null)
    {
        // if (!await _permissionsService.CheckEform(templateId,
        //         AuthConsts.EformClaims.CasesClaims.CaseUpdate))
        // {
        //     return Forbid();
        // }

        return Ok(await _backendConfigurationCompliancesService.Update(model, source).ConfigureAwait(false));
    }

    [HttpPut]
    [Route("cases/calendar")]
    public async Task<OperationResult> UpdateFromCalendar([FromBody] ReplyRequest model, [FromQuery] string source = null)
    {
        // #1300: `?source=compliance` (Detaljer) adds the future-task block; the calendar
        // sends no source and keeps its intended early completion.
        return await _backendConfigurationCompliancesService.UpdateFromCalendar(model, source);
    }
}