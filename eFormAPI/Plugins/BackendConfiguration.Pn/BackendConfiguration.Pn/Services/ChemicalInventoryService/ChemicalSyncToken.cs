// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System;
using System.Globalization;

/// <summary>
/// Opaque GetMyInventory token: "v2:" + UTC ticks of the query start minus
/// <see cref="Overlap"/>. The overlap resends rows committed while the
/// previous sync ran; clients upsert idempotently, so a duplicate is harmless
/// and a miss is impossible.
/// </summary>
public static class ChemicalSyncToken
{
    // v2 since R15: location ids are area ids now, so a "v1:" token gets a full load.
    private const string Prefix = "v2:";

    public static readonly TimeSpan Overlap = TimeSpan.FromSeconds(5);

    public static string Create(DateTime queryStartedAtUtc) =>
        Prefix + (queryStartedAtUtc - Overlap).Ticks.ToString(CultureInfo.InvariantCulture);

    /// <summary>The UTC instant to sync from, or null (= full load) for empty, garbage or future tokens.</summary>
    public static DateTime? Parse(string token, DateTime utcNow)
    {
        if (string.IsNullOrEmpty(token) || !token.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        if (!long.TryParse(token.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > utcNow.Ticks)
        {
            return null;
        }

        return new DateTime(ticks, DateTimeKind.Utc);
    }
}
