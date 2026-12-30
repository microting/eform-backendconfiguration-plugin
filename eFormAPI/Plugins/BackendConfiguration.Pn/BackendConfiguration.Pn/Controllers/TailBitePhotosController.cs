// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.


#nullable enable

namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Threading.Tasks;
using global::Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Services.TailBite;

/// <summary>The bytes of a shown tail-bite photo, for the web outbreak page (manager only). Every refusal is a bare 404.</summary>
[Authorize]
[Route("api/backend-configuration-pn/tail-bite/photos")]
public class TailBitePhotosController(ITailBiteAccess access, ITailBiteOutbreakPhotoService photos) : Controller
{
    [HttpGet("{photoUuid:guid}")]
    public async Task<IActionResult> Get(Guid photoUuid)
    {
        try
        {
            var site = await access.RequireCallerSiteAsync();
            var (content, contentType) = await photos.OpenForManagerAsync(site, photoUuid);
            Response.Headers["Content-Disposition"] = "inline";
            return File(content, contentType);
        }
        // RpcException: GrpcSiteResolver refuses an inactive or resigned account with Unauthenticated (ruling 10).
        catch (Exception e) when (e is TailBiteNotFoundException or TailBiteForbiddenException or RpcException)
        {
            return NotFound();
        }
    }
}
