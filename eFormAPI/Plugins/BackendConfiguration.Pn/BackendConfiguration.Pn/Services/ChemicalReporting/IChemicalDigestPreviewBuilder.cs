// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalReporting;

using System;
using System.Threading.Tasks;
using Infrastructure.Models.Chemicals;

public interface IChemicalDigestPreviewBuilder
{
    /// <summary>The next digest for one property as of <paramref name="utcNow"/>; ChemicalNotFoundException for an unknown property.</summary>
    Task<ChemicalDigestModel> BuildAsync(int propertyId, DateTime utcNow);
}
