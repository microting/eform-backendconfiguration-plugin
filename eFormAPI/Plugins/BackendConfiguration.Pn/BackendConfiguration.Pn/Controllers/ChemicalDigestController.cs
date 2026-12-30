// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Threading.Tasks;
using Infrastructure.Models.Chemicals;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Services.BackendConfigurationLocalizationService;
using Services.ChemicalReporting;

/// <summary>W5 "Eksempel på næste oversigt" (spec §11). Same prefix and policy as ChemicalsController.</summary>
[Authorize(Policy = BackendConfigurationClaims.AccessBackendConfigurationPlugin)]
// TODO(chemistry-GA): remove this gate (and its tests in ChemicalDigestControllerTests) with the one on ChemicalsController.
[FirstUserOnly]
[Route("api/backend-configuration-pn/chemicals")]
public class ChemicalDigestController(
    IChemicalDigestPreviewBuilder previewBuilder,
    IBackendConfigurationLocalizationService localizationService,
    TimeProvider timeProvider) : Controller
{
    [HttpGet("properties/{propertyId:int}/digest-preview")]
    public async Task<OperationDataResult<ChemicalDigestModel>> GetDigestPreview(int propertyId)
    {
        try
        {
            return new OperationDataResult<ChemicalDigestModel>(true,
                await previewBuilder.BuildAsync(propertyId, timeProvider.GetUtcNow().UtcDateTime).ConfigureAwait(false));
        }
        catch (Exception e)
        {
            return ChemicalsController.FailureResult<ChemicalDigestModel>(
                e, localizationService, ChemicalLocalizationKeys.ErrorWhileReadingChemicalDigest);
        }
    }
}
