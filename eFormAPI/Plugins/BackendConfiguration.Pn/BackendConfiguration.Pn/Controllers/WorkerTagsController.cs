// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Infrastructure.Models.WorkerTags;
using Services.BackendConfigurationWorkerTagsService;

/// <summary>
/// Worker groups ("teams"): the SDK tags that actually have worker members, as opposed
/// to the eForm/template tags that share the same <c>Tags</c> table. Separate from
/// <see cref="FileTagsController"/> (document tags) and from the core
/// <c>/api/tags/index</c> (all tags, template tagging included).
/// </summary>
[Authorize]
[Route("api/backend-configuration-pn/worker-tags")]
public class WorkerTagsController(IBackendConfigurationWorkerTagsService workerTagsService) : Controller
{
    /// <param name="propertyId">
    /// Optional (#1295): narrow to teams with at least one live member linked to this
    /// property and return those members' site ids per team. Omitted, the
    /// installation-wide list is returned unchanged.
    /// </param>
    [HttpGet]
    public async Task<OperationDataResult<List<WorkerTagModel>>> Index([FromQuery] int? propertyId)
    {
        return await workerTagsService.GetWorkerTags(propertyId);
    }
}
