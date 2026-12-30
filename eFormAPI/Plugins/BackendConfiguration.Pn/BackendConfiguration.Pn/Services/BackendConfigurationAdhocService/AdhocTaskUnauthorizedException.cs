// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;

/// <summary>
/// Thrown when a caller is authenticated (has a resolvable worker id) but is
/// not allowed to see or mutate the requested ad-hoc task - e.g. no property
/// access, or a non-creator attempting a creator-only mutation (update,
/// archive, reopen, delete). Façades (B5 gRPC / B6 REST) map this to
/// <c>PermissionDenied</c>.
/// </summary>
public class AdhocTaskUnauthorizedException : Exception
{
    public AdhocTaskUnauthorizedException(string message) : base(message)
    {
    }
}
