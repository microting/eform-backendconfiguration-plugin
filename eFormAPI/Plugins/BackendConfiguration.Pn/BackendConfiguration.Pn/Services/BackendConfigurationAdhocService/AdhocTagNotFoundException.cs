// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;

/// <summary>
/// Thrown when a caller asks for an <c>AdhocTag</c> that does not exist or is
/// soft-deleted (<c>WorkflowState == Removed</c>). Distinct from
/// <see cref="AdhocTaskNotFoundException"/> so façades (B5 gRPC / B6 REST) -
/// and callers reading the exception message - can tell a missing tag apart
/// from a missing task; both still map to <c>NotFound</c>.
/// </summary>
public class AdhocTagNotFoundException : Exception
{
    public int TagId { get; }

    public AdhocTagNotFoundException(int tagId)
        : base($"Adhoc tag {tagId} was not found.")
    {
        TagId = tagId;
    }
}
