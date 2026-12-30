// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;

/// <summary>
/// Thrown when a caller asks for an <c>AdhocArea</c> that does not exist or
/// is soft-deleted (<c>WorkflowState == Removed</c>). Sibling of
/// <see cref="AdhocTagNotFoundException"/>; both map to <c>NotFound</c> in
/// the façades.
/// </summary>
public class AdhocAreaNotFoundException : Exception
{
    public int AreaId { get; }

    public AdhocAreaNotFoundException(int areaId)
        : base($"Adhoc area {areaId} was not found.")
    {
        AreaId = areaId;
    }
}
