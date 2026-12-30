// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;

public static class TailBiteClock
{
    public static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan LateThreshold = TimeSpan.FromDays(7);

    public static DateTime EffectiveAt(DateTime registeredAtUtc, DateTime receivedAtUtc)
        => IsClamped(registeredAtUtc, receivedAtUtc) ? receivedAtUtc : registeredAtUtc;

    public static bool IsClamped(DateTime registeredAtUtc, DateTime receivedAtUtc)
        => registeredAtUtc - receivedAtUtc > FutureTolerance;

    public static bool IsLate(DateTime effectiveAtUtc, DateTime receivedAtUtc)
        => receivedAtUtc - effectiveAtUtc > LateThreshold;
}
