// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalReporting;

using System;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

/// <summary>The one place UTC instants and Europe/Copenhagen calendar days are converted for the Kemi reporting code.</summary>
public static class ChemicalCopenhagen
{
    public static DateTime ToCopenhagen(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), ChemicalAlertRules.Copenhagen);

    /// <summary>A Copenhagen wall-clock time as a UTC instant.</summary>
    public static DateTime FromCopenhagenLocal(DateTime local) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), ChemicalAlertRules.Copenhagen);

    /// <summary>Midnight at the start of the given Copenhagen calendar day, as a UTC instant.</summary>
    public static DateTime LocalMidnightToUtc(DateTime date) => FromCopenhagenLocal(date.Date);
}
