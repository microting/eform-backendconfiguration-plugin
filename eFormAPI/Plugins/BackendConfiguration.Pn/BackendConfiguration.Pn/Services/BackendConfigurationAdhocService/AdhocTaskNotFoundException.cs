// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;

/// <summary>
/// Thrown when a caller asks for an ad-hoc task (or a related row - area,
/// tag, comment target) that either does not exist or is soft-deleted
/// (<c>WorkflowState == Removed</c>). Façades (B5 gRPC / B6 REST) map this
/// to <c>NotFound</c>.
/// </summary>
public class AdhocTaskNotFoundException : Exception
{
    public int TaskId { get; }

    public AdhocTaskNotFoundException(int taskId)
        : base($"Adhoc task {taskId} was not found.")
    {
        TaskId = taskId;
    }
}
