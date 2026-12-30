// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BackendConfiguration.Pn.Services.PastOccurrenceCatchUp;

/// <summary>
/// Materialises missed backend-configuration occurrences since 2026-09-17 for
/// tenants with skipCloudDeploy enabled. Enumerates eligible series via the
/// read-only planner and creates Compliance rows via the event deploy service,
/// reusing existing idempotence logic. Called before every list read (gRPC,
/// web task tracker, compliance report). The frontend plugin runs no background jobs.
/// </summary>
public interface IPastOccurrenceCatchUpService
{
    /// <summary>
    /// Materialises missed occurrences for the specified properties (or all if
    /// null/empty), with an in-process 10-minute throttle per property unless
    /// bypassed.
    /// </summary>
    Task<PastOccurrenceCatchUpResult> CatchUpAsync(
        IReadOnlyCollection<int>? propertyIds, bool bypassThrottle, CancellationToken ct);
}

/// <summary>
/// Outcome of a past-occurrence catch-up run.
/// </summary>
public sealed record PastOccurrenceCatchUpResult(
    int Created,
    int AlreadyPresent,
    int Failed,
    int PropertiesProcessed);
