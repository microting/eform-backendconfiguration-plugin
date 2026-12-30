// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

/// <summary>
/// Who is calling. UserId is the eForm user id stamped on every row the call
/// writes (RegisteredByUserId, ByUserId, CreatedByUserId). WorkerId is the
/// caller's SDK site id (PropertyWorker.WorkerId), resolved by GrpcSiteResolver
/// for app calls; null for eForm web admins, whose reach is bounded by the
/// plugin's authorization policy instead of ChemicalWorkerPermission (spec §8).
/// </summary>
public sealed record ChemicalCaller(int UserId, int? WorkerId)
{
    public bool IsWebAdmin => WorkerId is null;

    public static ChemicalCaller App(int userId, int workerId) => new(userId, workerId);

    public static ChemicalCaller Web(int userId) => new(userId, null);
}
