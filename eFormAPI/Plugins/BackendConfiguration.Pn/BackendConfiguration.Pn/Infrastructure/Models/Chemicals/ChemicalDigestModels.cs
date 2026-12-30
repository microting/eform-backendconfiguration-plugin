// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.Chemicals;

using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>One line of the weekly digest (Plan D Contract C5). Deadline fields are set in the two deadline sections.</summary>
public sealed record ChemicalDigestItemModel(
    int PlacementId, int ChemicalId, string ProductName, string RegistrationNo, string LocationName, string PlacementNote,
    ChemicalDeadlineKindEnum? DeadlineKind, DateTime? Deadline, ChemicalAlertThresholdEnum? Threshold,
    int? Status, string StatusText, string RegisteredByName, DateTime? RegisteredAt);

/// <summary>
/// W5 preview of the next weekly digest for one property: the four sections of
/// Plan D Contract C5 ("Frist overskredet", "Frist inden for 6 måneder",
/// "Afmeldt eller udløbet", "Nye registreringer denne uge").
/// </summary>
public sealed record ChemicalDigestModel(
    int PropertyId, string PropertyName, int IsoWeek, DateTime GeneratedAt,
    IReadOnlyList<ChemicalDigestItemModel> PassedDeadlines,
    IReadOnlyList<ChemicalDigestItemModel> UpcomingDeadlines,
    IReadOnlyList<ChemicalDigestItemModel> DeregisteredOrExpired,
    IReadOnlyList<ChemicalDigestItemModel> NewRegistrations,
    IReadOnlyList<string> Recipients)
{
    /// <summary>The e-mail is sent only when this is true (spec §9); new registrations alone do not count.</summary>
    public bool HasActionItems => PassedDeadlines.Count > 0 || UpcomingDeadlines.Count > 0 || DeregisteredOrExpired.Count > 0;
}
